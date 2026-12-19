using System.Diagnostics;
using System.Text.Json.Nodes;
using AgentTeam.Cli;
using AgentTeam.Cli.Runner;
using AgentTeam.FakeCli;
using AgentTeam.Runner;

namespace AgentTeam.E2E.Tests;

/// <summary>
/// 006 T030 (quickstart Q6): attach from the built `team console` in a tmux pane. A real runner (`team up`, FakeCli as
/// claude) has a session; Enter on the agent gives the terminal to `team attach`: the fake CLI owns the pane (what is
/// typed reaches it), the runner shows `attached`, then `waiting` once the CLI exits, and the console comes back on the
/// same agent with the CLI's exit code. Skipped without tmux.
/// </summary>
public sealed class ConsoleAttachTests : IAsyncLifetime
{
    private const int FakeExitCode = 7;
    private static readonly string TeamExecutable = Path.Combine(AppContext.BaseDirectory, "team");

    private readonly string socket = "at-attach-" + Guid.NewGuid().ToString("N")[..8];
    private E2EHarness h = null!;
    private FakeCliPath fake = null!;
    private string dir = "";
    private string projectId = "";
    private string scripts = "";
    private bool tmuxStarted;

    /// <summary>The CLI's data folder (AGENT_TEAM_HOME of <see cref="E2EHarness.Env"/>), not the server's.</summary>
    private string CliData => Path.Combine(h.Home, ".agent-team");

    public async ValueTask InitializeAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), "tmux: Unix only");
        Assert.SkipWhen(FindOnPath("tmux") is null, "tmux is not installed");
        h = await E2EHarness.StartAsync();
        fake = FakeCliPath.Create();
        dir = h.NewProjectDir("shop");
        projectId = await h.InitProjectAsync(dir, "shop", ("dev-1", "dev"));
        scripts = h.NewProjectDir("scripts");
        await File.WriteAllTextAsync(Path.Combine(dir, ".team", "agents.json"),
            """{"version":1,"agents":[{"name":"dev-1","role":"dev","cli":"claude"}]}""");
        // The first turn acks its messages, so the runner goes back to waiting with a session.
        var recorded = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Recorded", "claude-first-turn.jsonl"))
            .Where(l => l.Trim().Length > 0).ToList();
        var ack = new JsonObject
        {
            ["fake"] = "exec",
            ["argv"] = new JsonArray("${TEAM_EXE}", "--as", "${TEAM_AGENT}", "ack", "--all"),
        }.ToJsonString();
        await File.WriteAllLinesAsync(Path.Combine(scripts, "dev-1.jsonl"), [recorded[0], ack, .. recorded.Skip(1)]);
    }

    public async ValueTask DisposeAsync()
    {
        if (h is null)
        {
            return;
        }
        if (tmuxStarted)
        {
            await TmuxAsync("kill-server");
        }
        await TeamAsync("stop", "--all", "--now");
        var files = Files();
        if (files.IsRunnerLocked() && files.ReadState() is { } state)
        {
            Kill(state.Pid);
        }
        foreach (var start in fake.ReadLog().Where(r => r.Event == "start"))
        {
            Kill(start.Pid);
        }
        fake.Dispose();
        await h.DisposeAsync();
    }

    [Fact]
    public async Task Enter_gives_the_terminal_to_the_cli_and_the_console_comes_back_on_the_agent_with_the_exit_code()
    {
        var up = await TeamAsync("up", "dev-1");
        Assert.True(up.Exit == 0, up.Error + up.Out);
        await EventuallyAsync(() => Files().ReadState()?.State == RunnerStatus.Waiting, "runner waiting");
        var send = await TeamAsync("send", "dev-1", "build the login page");
        Assert.True(send.Exit == 0, send.Error);
        await EventuallyAsync(() => Files().ReadState() is { State: RunnerStatus.Waiting, SessionCreated: true, LastTurn.EndedAt: not null },
            "first turn done (the session exists)");

        // In the project folder the console opens on the project view, agents pane.
        var exitFile = Path.Combine(h.Home, "console.exit");
        await TmuxAsync("new-session", "-d", "-s", "console", "-x", "100", "-y", "30", "-c", dir,
            "sh", "-c", "\"$@\"; echo $? > \"$0\"", exitFile,
            "env", "-u", "TEAM_AGENT", "-u", "AGENT_TEAM_RUNNER", "-u", "AGENT_TEAM_PROJECT", "-u", "AGENT_TEAM_SERVER",
            $"HOME={h.Home}", $"{CliEnvironment.HomeVariable}={CliData}", $"PATH={fake.PathVariable}",
            $"FAKE_CLI_LOG={fake.LogFile}", "FAKE_CLI_ATTACH_INPUT=1", $"FAKE_CLI_EXIT={FakeExitCode}",
            TeamExecutable, "console");
        tmuxStarted = true;
        await PaneWhenAsync(s => s.Contains("> dev-1 [waiting]", StringComparison.Ordinal));

        await TmuxAsync("send-keys", "-t", "console", "Enter");
        await PaneWhenAsync(s => s.Contains("fake-cli claude: attached, type a line", StringComparison.Ordinal));
        await EventuallyAsync(() => RunnerStatusReader.Read(Files()).Display == DisplayState.Attached, "runner attached");
        await TmuxAsync("send-keys", "-t", "console", "hello from the console", "Enter");

        // The exit line is printed on the plain terminal before the new application opens: wait for the view as well
        // (under load that takes a while), the same project view with the same agent selected.
        await PaneWhenAsync(s => s.Contains($"dev-1: the CLI exited with code {FakeExitCode}", StringComparison.Ordinal)
            && s.Contains("> dev-1 [", StringComparison.Ordinal), seconds: 20);
        var input = Assert.Single(fake.ReadLog(), r => r.Event == "input");
        Assert.Equal("hello from the console", input.Stdout);
        var attach = Assert.Single(fake.ReadLog(), r => r.Event == "start" && !r.Argv.Contains("-p") && !r.Argv.Contains("--version"));
        Assert.Equal(["--resume", Files().ReadState()!.SessionId], attach.Argv.Take(2));
        await EventuallyAsync(() => RunnerStatusReader.Read(Files()).Display == DisplayState.Waiting, "runner waiting after the detach");
        await PaneWhenAsync(s => s.Contains("> dev-1 [waiting]", StringComparison.Ordinal));

        await TmuxAsync("send-keys", "-t", "console", "q");
        // The exit code comes from the wrapper's file: under load tmux sometimes reports a dead pane without a status.
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!File.Exists(exitFile) || (await File.ReadAllTextAsync(exitFile)).Trim().Length == 0)
        {
            Assert.True(DateTime.UtcNow < deadline,
                $"console did not quit on q:\n{(await TmuxAsync("capture-pane", "-p", "-t", "console")).Out}");
            await Task.Delay(50);
        }
        Assert.Equal("0", (await File.ReadAllTextAsync(exitFile)).Trim());
    }

    private RunnerFiles Files() => RunnerFiles.For(CliData, projectId, "dev-1");

    /// <summary>A human command in-process; the runners it starts get the FakeCli on PATH and the test's data folder.</summary>
    private async Task<(int Exit, string Out, string Error)> TeamAsync(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var children = new Dictionary<string, string>(fake.Environment)
        {
            [CliEnvironment.HomeVariable] = CliData,
            ["HOME"] = h.Home,
            ["FAKE_CLI_SCRIPT"] = scripts,
            ["TEAM_EXE"] = TeamExecutable,
            [CliEnvironment.AgentVariable] = "",
            [RunnerEnvironment.Runner] = "",
        };
        var env = h.Env(dir) with
        {
            Out = output,
            Error = error,
            Variables = new Dictionary<string, string?> { [CliEnvironment.HomeVariable] = CliData, ["PATH"] = fake.PathVariable },
            TeamExecutable = TeamExecutable,
            Processes = new EnvironmentHost(new ProcessHost(), children),
        };
        var exit = await Task.Run(() => CliApp.RunAsync(["--as", "human", .. args], env));
        return (exit, output.ToString(), error.ToString());
    }

    private async Task<string> PaneWhenAsync(Func<string, bool> condition, int seconds = 10)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        var last = "";
        while (DateTime.UtcNow < deadline)
        {
            last = (await TmuxAsync("capture-pane", "-p", "-t", "console")).Out;
            if (condition(last))
            {
                return last;
            }
            await Task.Delay(50);
        }
        Assert.Fail($"the pane never matched:\n{last}");
        return last;
    }

    private static Task EventuallyAsync(Func<bool> condition, string what, int seconds = 15) =>
        EventuallyAsync(() => Task.FromResult(condition()), what, seconds);

    private static async Task EventuallyAsync(Func<Task<bool>> condition, string what, int seconds = 15)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting for: {what}");
            await Task.Delay(50);
        }
    }

    private async Task<(bool Ok, string Out)> TmuxAsync(params string[] args)
    {
        var info = new ProcessStartInfo("tmux") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        // Own server and config: the pane stays after the console exits, so a crash is visible in the capture.
        var config = Path.Combine(h.Root, "tmux.conf");
        if (!File.Exists(config))
        {
            await File.WriteAllTextAsync(config, "set -g remain-on-exit on\n");
        }
        info.ArgumentList.Add("-f");
        info.ArgumentList.Add(config);
        info.ArgumentList.Add("-L");
        info.ArgumentList.Add(socket);
        foreach (var arg in args)
        {
            info.ArgumentList.Add(arg);
        }
        using var process = Process.Start(info)!;
        var output = await process.StandardOutput.ReadToEndAsync();
        await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode == 0, output);
    }

    private static void Kill(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            // Only what this test started (team run-agent, the FakeCli): a pid that ended may belong to someone else now.
            if (process.ProcessName is "team" || process.ProcessName.StartsWith("AgentTeam.Fake", StringComparison.Ordinal))
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // already gone
        }
    }

    private static string? FindOnPath(string program) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(d => Path.Combine(d, program)).FirstOrDefault(File.Exists);
}
