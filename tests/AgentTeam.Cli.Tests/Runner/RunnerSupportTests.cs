using AgentTeam.Cli.Runner;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>Runner pieces added in T-4 (specs/005 contracts/runner.md): interrupt file, CLI environment, process host, --version.</summary>
public sealed class RunnerSupportTests : IDisposable
{
    readonly TempDirs dirs = new();
    readonly RunnerFiles files;

    public RunnerSupportTests()
    {
        files = RunnerFiles.For(dirs.DataDir, "01PROJECT", "be-dev");
        files.EnsureDirectory();
    }

    public void Dispose() => dirs.Dispose();

    [Fact]
    public void Interrupt_request_is_written_read_and_cleared()
    {
        Assert.Null(files.ReadInterrupt());
        var at = new DateTimeOffset(2026, 12, 11, 20, 0, 0, TimeSpan.Zero);

        files.RequestInterrupt(new InterruptRequest("attach", at));

        Assert.Equal(new InterruptRequest("attach", at), files.ReadInterrupt());
        var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(files.InterruptPath)).RootElement;
        Assert.Equal("attach", json.GetProperty("by").GetString());
        Assert.Equal(at, json.GetProperty("at").GetDateTimeOffset());
        files.ClearInterrupt();
        Assert.Null(files.ReadInterrupt());
        files.ClearInterrupt();
    }

    [Fact]
    public void Runner_environment_adds_the_runner_variables_over_the_adapter_ones()
    {
        var agent = new RunnerAgent("01PROJECT", "http://127.0.0.1:5199",
            new AgentSpec { Name = "be-dev", Role = "dev", Cli = "claude", Workdir = "/work/shop" });
        var invocation = new CliInvocation("/usr/bin/claude", ["-p", "hi"], "/work/shop",
            new Dictionary<string, string> { ["MCP_TOOL_TIMEOUT"] = "960000", ["TEAM_AGENT"] = "someone-else" });

        var applied = RunnerEnvironment.Apply(invocation, files, agent);

        Assert.Equal(invocation.FileName, applied.FileName);
        Assert.Equal(invocation.Arguments, applied.Arguments);
        Assert.Equal(invocation.WorkingDirectory, applied.WorkingDirectory);
        Dictionary<string, string> expected = new()
        {
            ["MCP_TOOL_TIMEOUT"] = "960000",
            ["TEAM_AGENT"] = "be-dev",
            ["AGENT_TEAM_RUNNER"] = "1",
            ["AGENT_TEAM_RUNNER_DIR"] = files.Directory,
            ["AGENT_TEAM_PROJECT"] = "01PROJECT",
            ["AGENT_TEAM_SERVER"] = "http://127.0.0.1:5199",
        };
        Assert.Equal(expected.OrderBy(e => e.Key, StringComparer.Ordinal), applied.Environment.OrderBy(e => e.Key, StringComparer.Ordinal));
    }

    [Fact]
    public void Cli_environment_starts_real_processes_by_default()
    {
        var env = Cli.Offline(dirs);

        Assert.IsType<ProcessHost>(env.Processes);
    }

    [Fact]
    public async Task Read_version_is_not_blocked_by_a_lot_of_stderr()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("sh script");
            return;
        }
        var script = Path.Combine(dirs.Root, "noisy");
        File.WriteAllText(script, "#!/bin/sh\nhead -c 300000 /dev/zero | tr '\\0' x >&2\necho '2.1.341 (Claude Code)'\n");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var output = await ExecutableLocator.ReadVersionAsync(script, new Dictionary<string, string>(), TimeSpan.FromSeconds(5), CancellationToken.None);

        Assert.Equal("2.1.341 (Claude Code)", output);
    }

    [Fact]
    public async Task A_version_probe_cancelled_by_the_caller_is_killed_and_reaped()
    {
        // PR #14 second review (item 7): Ctrl+C on doctor/up/run-agent must not leave a hung `--version` behind.
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("sh script");
            return;
        }
        var pidFile = Path.Combine(dirs.Root, "probe.pid");
        var script = Path.Combine(dirs.Root, "hung");
        File.WriteAllText(script, $"#!/bin/sh\necho $$ > '{pidFile}'\nexec sleep 60\n");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using var cts = new CancellationTokenSource();

        var probe = ExecutableLocator.ReadVersionAsync(script, new Dictionary<string, string>(), TimeSpan.FromSeconds(60), cts.Token);
        for (var i = 0; i < 500 && !(File.Exists(pidFile) && File.ReadAllText(pidFile).Trim().Length > 0); i++)
            await Task.Delay(10);
        var pid = int.Parse(File.ReadAllText(pidFile).Trim(), System.Globalization.CultureInfo.InvariantCulture);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => probe.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.False(Directory.Exists($"/proc/{pid}"), "the probe should be killed and reaped");
    }

    [Theory]
    [InlineData(@"C:\npm\copilot.cmd", true)]
    [InlineData(@"C:\npm\copilot.BAT", true)]
    [InlineData(@"C:\npm\copilot.exe", false)]
    [InlineData("/usr/bin/claude", false)]
    public void Batch_launchers_are_not_supported(string path, bool batch)
    {
        // PR #14 second review (item 2): never run through cmd.exe.
        Assert.Equal(batch ? $"batch launcher {path} is not supported; install the native executable" : null,
            ExecutableLocator.BatchLauncherProblem(path));
    }
}
