using System.Diagnostics;
using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>QA regression tests for 005-BE1 (T-1): cases beyond the developer's tests.</summary>
public sealed class RunnerFoundationsQaTests : IDisposable
{
    private const string ProjectId = "01M98EF09BVNVH3W61E2EAB0RK";
    private readonly TempDirs dirs = new();

    public void Dispose() => dirs.Dispose();

    // ---- agents.json -------------------------------------------------------------------------------------------

    /// <summary>A repeated key must not silently pick one value (e.g. a second "permissions" overriding the first).</summary>
    [Theory]
    [InlineData("""{ "version": 1, "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "claude" } ] }""", "version")]
    [InlineData("""{ "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "claude", "permissions": "readonly", "permissions": "trusted", "acceptRisk": true } ] }""", "agents[0].permissions")]
    [InlineData("""{ "version": 1, "defaults": { "permissions": "ask", "permissions": "edits" }, "agents": [ { "name": "a", "role": "dev", "cli": "claude" } ] }""", "defaults.permissions")]
    public void A_repeated_property_is_a_validation_error(string json, string field)
    {
        WriteAgents(json);

        var error = Assert.Throws<CliException>(() => AgentsFile.Load(dirs.Project));

        Assert.Equal(ErrorCodes.ValidationError, error.Code);
        Assert.Contains(field.Split('.')[^1], error.Message, StringComparison.Ordinal);
        Assert.Contains("agents.json", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_workdir_that_is_a_file_is_rejected()
    {
        File.WriteAllText(Path.Combine(dirs.Project, "notes.txt"), "x");
        WriteAgents("""{ "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "claude", "workdir": "notes.txt" } ] }""");

        var error = Assert.Throws<CliException>(() => AgentsFile.Load(dirs.Project));

        Assert.Equal(ErrorCodes.ValidationError, error.Code);
        Assert.Contains("agents[0].workdir", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rules_are_kept_verbatim_in_order()
    {
        WriteAgents("""
            { "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "claude",
              "allow": ["Bash(git log --oneline:*)", "Edit(src/**)"], "deny": ["Bash(rm:*)", "WebFetch"] } ] }
            """);

        var agent = Assert.Single(AgentsFile.Load(dirs.Project));

        Assert.Equal(["Bash(git log --oneline:*)", "Edit(src/**)"], agent.Allow);
        Assert.Equal(["Bash(rm:*)", "WebFetch"], agent.Deny);
    }

    // ---- locks across processes --------------------------------------------------------------------------------

    /// <summary>runner.md: the OS releases the locks when the holder dies (a crashed runner must not block the next one).</summary>
    [Theory]
    [InlineData("runner")]
    [InlineData("session")]
    public async Task A_lock_held_by_another_process_blocks_and_is_freed_when_that_process_dies(string which)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && File.Exists("/usr/bin/flock"), "needs util-linux flock");
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");
        files.EnsureDirectory();
        var path = which == "runner" ? files.RunnerLockPath : files.SessionLockPath;
        Func<FileLock?> tryLock = which == "runner" ? files.TryLockRunner : files.TryLockSession;

        using var holder = Process.Start(new ProcessStartInfo("/usr/bin/flock") { ArgumentList = { "-x", path, "sleep", "60" } })!;
        try
        {
            await WaitUntilAsync(() => which == "runner" ? files.IsRunnerLocked() : files.IsSessionLocked());
            Assert.Null(tryLock());
        }
        finally
        {
            holder.Kill(entireProcessTree: true);
            await holder.WaitForExitAsync(TestContext.Current.CancellationToken);
        }

        await WaitUntilAsync(() => !(which == "runner" ? files.IsRunnerLocked() : files.IsSessionLocked()));
        using var mine = tryLock();
        Assert.NotNull(mine);
    }

    // ---- state.json --------------------------------------------------------------------------------------------

    /// <summary>`runners` reads state.json while the runner rewrites it: a reader never sees a partial file.</summary>
    [Fact]
    public async Task State_is_never_read_half_written()
    {
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");
        var state = new RunnerState
        {
            Agent = "be-dev",
            ProjectId = ProjectId,
            Cli = "claude",
            Pid = 42,
            State = RunnerStatus.Waiting,
            Since = DateTimeOffset.UnixEpoch,
            SessionId = Guid.NewGuid().ToString(),
            LastError = new string('x', 64 * 1024),
        };
        files.WriteState(state);

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var writer = Task.Run(() =>
        {
            var n = 0;
            while (!stop.IsCancellationRequested)
            {
                files.WriteState(state with { Pid = ++n, State = n % 2 == 0 ? RunnerStatus.Running : RunnerStatus.Waiting });
            }
        });
        var reads = 0;
        while (!stop.IsCancellationRequested)
        {
            var read = files.ReadState();
            Assert.NotNull(read);
            Assert.Equal(state.LastError, read.LastError);
            reads++;
        }

        await writer;
        Assert.True(reads > 10, $"only {reads} reads");
        Assert.Empty(Directory.GetFiles(files.Directory, "*.tmp"));
    }

    // ---- helpers -----------------------------------------------------------------------------------------------

    private void WriteAgents(string json)
    {
        var folder = Directory.CreateDirectory(Path.Combine(dirs.Project, ".team")).FullName;
        File.WriteAllText(Path.Combine(folder, "agents.json"), json);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "condition not met in 10 s");
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
    }
}
