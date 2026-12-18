using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentTeam.Cli.Client;
using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;
using AgentTeam.FakeCli;

namespace AgentTeam.E2E.Tests;

/// <summary>
/// Feature 005 end to end (T080/T081), first stage: real Kestrel server + SQLite, the real <see cref="RunnerLoop"/> and
/// <see cref="ProcessHost"/>, the real Claude/Copilot adapters, and the FakeCli as the agent's CLI. The fake replays the
/// spike recordings (session id replaced) and runs real `team` commands (ack, send) as the agent would.
/// Runners are in-process here; the same scenarios move to `team up` / `run-agent` processes when T-6 lands.
/// </summary>
public sealed class RunnerScenarioTests : IAsyncLifetime
{
    private static readonly RunnerTimings Timings = new()
    {
        TurnBackoff = [TimeSpan.FromMilliseconds(200)],
        ServerBackoff = [TimeSpan.FromMilliseconds(200)],
        Poll = TimeSpan.FromMilliseconds(50),
        WaitPerCall = TimeSpan.FromSeconds(5),
    };

    private E2EHarness h = null!;
    private FakeCliPath fake = null!;
    private string dir = "";
    private string projectId = "";
    private string scripts = "";
    private readonly List<(RunnerFiles Files, Task<RunnerExit> Run)> runners = [];

    public async ValueTask InitializeAsync()
    {
        h = await E2EHarness.StartAsync();
        fake = FakeCliPath.Create();
        dir = h.NewProjectDir("shop");
        projectId = await h.InitProjectAsync(dir, "shop", ("dev-1", "dev"), ("tester", "tester"));
        scripts = h.NewProjectDir("scripts");
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var (files, run) in runners)
        {
            if (!run.IsCompleted)
            {
                files.RequestStop(new StopRequest(true, DateTimeOffset.UtcNow));
            }
        }

        foreach (var (_, run) in runners)
        {
            try
            {
                await run.WaitAsync(TimeSpan.FromSeconds(15));
            }
            catch (Exception)
            {
                // reported by the test itself
            }
        }

        fake.Dispose();
        await h.DisposeAsync();
    }

    // ---- US1 ---------------------------------------------------------------------------------------------------

    /// <summary>US1 scenarios 2 and 3, SC-002 (turn within 5 s), SC-005 (explicit permission flags in the log).</summary>
    [Theory]
    [InlineData("claude")]
    [InlineData("copilot")]
    public async Task A_message_starts_one_turn_within_5_s_busy_meanwhile_and_the_next_resumes_the_same_session(string cli)
    {
        Script("dev-1", cli, Sleep(1500), Exec("--as", "${TEAM_AGENT}", "ack", "--all"));
        var files = StartRunner("dev-1", "dev", cli);
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Waiting, "runner waiting");

        var clock = Stopwatch.StartNew();
        await HumanSendsAsync("dev-1", "please build the login page");
        await Eventually(() => Starts().Count == 1, "first turn started");
        var firstLatency = clock.Elapsed;
        await EventuallyAsync(async () => await StatusAsync("dev-1") == AgentStatus.Busy, "busy during the turn");
        await Eventually(() => files.ReadState() is { State: RunnerStatus.Waiting, SessionCreated: true }, "first turn done");
        Assert.NotEqual(AgentStatus.Busy, await StatusAsync("dev-1"));
        Assert.Empty(await InboxAsync("dev-1"));

        clock.Restart();
        await HumanSendsAsync("dev-1", "now add the logout button");
        await Eventually(() => Starts().Count == 2, "second turn started");
        var secondLatency = clock.Elapsed;
        // SC-002 (turn within 5 s) on the warm path: the second turn resumes the session. The first one also pays for the
        // first fake CLI start and the session creation, so it gets a looser bound (T-20 review).
        Assert.True(secondLatency < TimeSpan.FromSeconds(5), $"SC-002: second turn started after {secondLatency} (first {firstLatency})");
        Assert.True(firstLatency < TimeSpan.FromSeconds(15), $"first turn (session creation) started after {firstLatency}, bound 15 s");
        await Eventually(() => files.ReadState() is { State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "second turn done");

        var state = files.ReadState()!;
        var (first, second) = (Starts()[0].Argv, Starts()[1].Argv);
        Assert.Contains("please build the login page", string.Join(' ', first), StringComparison.Ordinal);
        Assert.Contains("now add the logout button", string.Join(' ', second), StringComparison.Ordinal);
        Assert.Contains(first, a => a.EndsWith(state.SessionId, StringComparison.Ordinal) && a.Length > 0);
        Assert.Contains(first, a => a.StartsWith("--session-id", StringComparison.Ordinal));
        Assert.Contains(second, a => a.StartsWith("--resume", StringComparison.Ordinal));
        Assert.Contains(second, a => a.EndsWith(state.SessionId, StringComparison.Ordinal));
        Assert.Equal(TurnOutcome.Ok, state.LastTurn!.Outcome);
        Assert.Equal(0, state.ConsecutiveFailures);

        // SC-005: every turn_start in the log carries the profile's explicit permission flags.
        var turnStarts = Log(files).Where(e => (string?)e["event"] == "turn_start").ToList();
        Assert.Equal(2, turnStarts.Count);
        var flag = cli == "claude" ? "--permission-mode" : "--allow-tool=shell(team:*)";
        Assert.All(turnStarts, e => Assert.Contains(e["args"]!.AsArray(), a => (string?)a == flag));

        // The CLI ran as the agent, inside the runner's environment.
        Assert.All(Starts(), s =>
        {
            Assert.Equal("dev-1", s.Env["TEAM_AGENT"]);
            Assert.Equal("1", s.Env["AGENT_TEAM_RUNNER"]);
            Assert.Equal(projectId, s.Env["AGENT_TEAM_PROJECT"]);
            Assert.Equal(h.ServerUrl, s.Env["AGENT_TEAM_SERVER"]);
            Assert.Equal(Path.GetFullPath(dir), Path.GetFullPath(s.Cwd));
        });
    }

    /// <summary>
    /// 008 US1: Codex chooses its own session id. The first turn carries none, the runner stores the thread id from the
    /// stream, the next message resumes that same thread, and `team logs` shows the turns readably.
    /// </summary>
    [Fact]
    public async Task Codex_first_turn_creates_its_own_session_and_the_next_message_resumes_it()
    {
        Script("dev-1", "codex", Exec("--as", "${TEAM_AGENT}", "ack", "--all"));
        var files = StartRunner("dev-1", "dev", "codex");
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Waiting, "runner waiting");
        Assert.Equal("", files.ReadState()!.SessionId);
        Assert.False(files.ReadState()!.SessionCreated);

        await HumanSendsAsync("dev-1", "please build the login page");
        await Eventually(() => files.ReadState() is { State: RunnerStatus.Waiting, SessionCreated: true }, "first turn done");
        var thread = files.ReadState()!.SessionId;
        Assert.True(Guid.TryParse(thread, out _), $"thread id '{thread}'");

        await HumanSendsAsync("dev-1", "now add the logout button");
        await Eventually(() => Starts().Count == 2, "second turn started");
        await Eventually(() => files.ReadState() is { State: RunnerStatus.Waiting, LastTurn.EndedAt: not null } s && s.LastTurn.Outcome == TurnOutcome.Ok, "second turn done");

        var (first, second) = (Starts()[0].Argv, Starts()[1].Argv);
        Assert.Equal("exec", first[0]);
        Assert.DoesNotContain("resume", first);
        Assert.DoesNotContain(thread, first);
        Assert.Contains("please build the login page", string.Join(' ', first), StringComparison.Ordinal);
        Assert.Equal(["exec", "resume"], second.Take(2));
        Assert.Contains(thread, second);
        Assert.Contains("now add the logout button", string.Join(' ', second), StringComparison.Ordinal);
        Assert.Equal(thread, files.ReadState()!.SessionId);
        Assert.DoesNotContain(Log(files), e => (string?)e["event"] == "session_changed");

        // Explicit sandbox flags on every turn (the `edits` profile).
        var turnStarts = Log(files).Where(e => (string?)e["event"] == "turn_start").ToList();
        Assert.Equal(2, turnStarts.Count);
        Assert.All(turnStarts, e => Assert.Contains(e["args"]!.AsArray(), a => (string?)a == "sandbox_mode=workspace-write"));

        var logs = await h.TeamAsync(dir, "logs", "dev-1", "--turns", "2");
        Assert.True(logs.ExitCode == 0, logs.Error);
        Assert.Contains("result: ok", logs.Out, StringComparison.Ordinal);
    }

    /// <summary>spec edge case: messages the agent did not acknowledge do not start new turns (wait returns only new ones).</summary>
    [Fact]
    public async Task Messages_the_agent_did_not_acknowledge_do_not_start_more_turns()
    {
        Script("dev-1", "claude");
        var files = StartRunner("dev-1", "dev", "claude");
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Waiting, "runner waiting");

        await HumanSendsAsync("dev-1", "please build");
        await Eventually(() => files.ReadState() is { SessionCreated: true, State: RunnerStatus.Waiting }, "turn done");
        await Task.Delay(3000);

        Assert.Single(Starts());
        Assert.Single(await InboxAsync("dev-1"));
    }

    /// <summary>US1 scenario 6: three failed turns in a row → runner failed + bug to human with the last error.</summary>
    [Fact]
    public async Task Three_failed_turns_stop_the_runner_and_tell_human()
    {
        Script("dev-1", "claude", Stderr("fatal: something broke"), ExitWith(1));
        var files = StartRunner("dev-1", "dev", "claude");
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Waiting, "runner waiting");

        await HumanSendsAsync("dev-1", "please build");
        var exit = await runners[0].Run.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(RunnerExit.Failed, exit);
        Assert.Equal(3, Starts().Count);
        var state = files.ReadState()!;
        Assert.Equal(RunnerStatus.Failed, state.State);
        // T-21: the recorded script names our session before failing, so the CLI did create it.
        Assert.True(state.SessionCreated);
        var bug = Assert.Single(await InboxAsync("human"), m => m.Type == MessageType.Bug);
        Assert.Contains("dev-1", bug.Body, StringComparison.Ordinal);
        Assert.Contains("something broke", bug.Body, StringComparison.Ordinal);
    }

    /// <summary>US1 scenario 8: a runner that crashed mid-turn hands the unacknowledged messages to one recovery turn.</summary>
    [Fact]
    public async Task After_a_crash_mid_turn_the_unacknowledged_messages_get_one_recovery_turn()
    {
        await HumanSendsAsync("dev-1", "message from before the crash");
        var files = RunnerFiles.For(Path.Combine(h.Home, ".agent-team"), projectId, "dev-1");
        files.WriteState(new RunnerState
        {
            Agent = "dev-1",
            ProjectId = projectId,
            Cli = "claude",
            Pid = 999999,
            State = RunnerStatus.Running,
            Since = DateTimeOffset.UtcNow.AddMinutes(-1),
            SessionId = Guid.NewGuid().ToString(),
            SessionCreated = true,
            TurnInProgress = true,
        });
        Script("dev-1", "claude", Exec("--as", "${TEAM_AGENT}", "ack", "--all"));

        StartRunner("dev-1", "dev", "claude");
        await Eventually(() => files.ReadState() is { State: RunnerStatus.Waiting, TurnInProgress: false } && Starts().Count == 1, "recovery turn done");
        await Task.Delay(1000);

        var argv = string.Join(' ', Assert.Single(Starts()).Argv);
        Assert.Contains(Prompts.RecoveryLine, argv, StringComparison.Ordinal);
        Assert.Contains("message from before the crash", argv, StringComparison.Ordinal);
        Assert.Contains("--resume", argv, StringComparison.Ordinal);
        Assert.Empty(await InboxAsync("dev-1"));
    }

    // ---- US5 / SC-004 ------------------------------------------------------------------------------------------

    /// <summary>T081 (first stage): dev (claude) and tester (copilot) runners hand work to each other with no human action.</summary>
    [Fact]
    public async Task Dev_and_tester_runners_complete_a_handoff_round_with_no_human_action()
    {
        Script("dev-1", "claude",
            Exec("--as", "${TEAM_AGENT}", "ack", "--all"),
            Exec("--as", "${TEAM_AGENT}", "send", "tester", "login ready for testing", "--type", "handoff", "--thread", "login",
                "--ref", "branch:feat/login"));
        Script("tester", "copilot",
            Exec("--as", "${TEAM_AGENT}", "ack", "--all"),
            Exec("--as", "${TEAM_AGENT}", "send", "human", "PASS: login verified", "--type", "status", "--thread", "login"));
        var dev = StartRunner("dev-1", "dev", "claude");
        var tester = StartRunner("tester", "tester", "copilot");
        await Eventually(() => dev.ReadState()?.State == RunnerStatus.Waiting && tester.ReadState()?.State == RunnerStatus.Waiting, "both waiting");

        await HumanSendsAsync("dev-1", "implement the login page", "--type", "task", "--thread", "login");
        await EventuallyAsync(async () => (await InboxAsync("human")).Any(m => m.Type == MessageType.Status), "tester's status to human", 30);

        var status = Assert.Single(await InboxAsync("human"), m => m.Type == MessageType.Status);
        Assert.Equal("tester@default", status.From);
        Assert.Equal(["claude", "copilot"], Starts().Select(s => s.Cli));
        Assert.Equal(["dev-1", "tester"], Starts().Select(s => s.Env["TEAM_AGENT"]));
        var thread = (await h.TeamAsync(dir, "--json", "thread", "login")).Json<List<MessageDto>>();
        Assert.Equal([MessageType.Task, MessageType.Handoff, MessageType.Status], thread.Select(m => m.Type));
        await Eventually(() => dev.ReadState()?.State == RunnerStatus.Waiting && tester.ReadState()?.State == RunnerStatus.Waiting, "both waiting again");
        Assert.Empty(await InboxAsync("dev-1"));
        Assert.Empty(await InboxAsync("tester"));
    }

    // ---- T-10: turn clock and permission questions ----------------------------------------------------------

    /// <summary>
    /// The turn clock pauses while a permission question waits (T-10), but only a real one: a permission.json the agent
    /// writes itself (its shell has AGENT_TEAM_RUNNER_DIR), or one left by a permit that died, must not switch the
    /// turn timeout off.
    /// </summary>
    [Fact]
    public async Task A_permission_file_written_by_the_agent_does_not_switch_off_the_turn_timeout()
    {
        var forged = """{"questionId":"01FORGED0000000000000000QQ","tool":"Bash","since":"2026-01-01T00:00:00Z"}""";
        Script("dev-1", "claude",
            new JsonObject { ["fake"] = "exec", ["argv"] = new JsonArray("/bin/sh", "-c", "printf '%s' \"$1\" > \"$AGENT_TEAM_RUNNER_DIR/permission.json\"", "sh", forged) }.ToJsonString(),
            Sleep(20_000));
        var files = StartRunner("dev-1", "dev", "claude", Timings with { TurnTimeoutUnit = TimeSpan.FromMilliseconds(100) }); // 60 "minutes" -> 6 s
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Waiting, "runner waiting");

        await HumanSendsAsync("dev-1", "work");
        await Eventually(() => File.Exists(files.PermissionPath), "agent wrote permission.json");
        await Eventually(() => files.ReadState()?.LastTurn is { Outcome: not null }, "turn ended", 30);
        Assert.Equal(TurnOutcome.Timeout, files.ReadState()!.LastTurn!.Outcome);
    }

    // ---- US2 / SC-006: attach ----------------------------------------------------------------------------------

    /// <summary>SC-006: no turn starts while the human is attached; the message waits and runs right after detach.</summary>
    [Fact]
    public async Task No_turn_starts_while_the_human_is_attached()
    {
        Script("dev-1", "claude", Exec("--as", "${TEAM_AGENT}", "ack", "--all"));
        var files = StartRunner("dev-1", "dev", "claude");
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Waiting, "runner waiting");
        await HumanSendsAsync("dev-1", "first message");
        await Eventually(() => files.ReadState() is { SessionCreated: true, State: RunnerStatus.Waiting }, "session created");

        var attach = AttachAsync("dev-1", now: false, sessionSeconds: 4);
        await Eventually(() => Starts().Count == 2, "interactive CLI started");
        var attached = Starts()[1];
        Assert.DoesNotContain("-p", attached.Argv);
        Assert.Equal(["--resume", files.ReadState()!.SessionId], attached.Argv.Take(2));

        await HumanSendsAsync("dev-1", "message while attached");
        await Task.Delay(2500);
        Assert.Equal(2, Starts().Count); // SC-006: still only the first turn and the attach

        var (exit, output) = await attach;
        Assert.True(exit == 0, output);
        await Eventually(() => Starts().Count == 3, "turn after detach");
        Assert.Contains("message while attached", string.Join(' ', Starts()[2].Argv), StringComparison.Ordinal);
        var events = Log(files).Where(e => (string?)e["kind"] == "runner").Select(e => (string)e["event"]!).ToList();
        Assert.Contains("attached", events);
        Assert.Contains("detached", events);
        Assert.Contains("attach_wait", events);
    }

    /// <summary>US2 with --now: the running turn is interrupted (not a failure, no backoff), then the human is attached.</summary>
    [Fact]
    public async Task Attach_now_interrupts_the_running_turn_without_counting_a_failure()
    {
        Script("dev-1", "claude", Exec("--as", "${TEAM_AGENT}", "ack", "--all"));
        var files = StartRunner("dev-1", "dev", "claude");
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Waiting, "runner waiting");
        await HumanSendsAsync("dev-1", "first message");
        await Eventually(() => files.ReadState() is { SessionCreated: true, State: RunnerStatus.Waiting }, "session created");

        Script("dev-1", "claude", Sleep(60_000));
        await HumanSendsAsync("dev-1", "a long job");
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Running && Starts().Count == 2, "long turn running");

        var clock = Stopwatch.StartNew();
        var (exit, output) = await AttachAsync("dev-1", now: true, sessionSeconds: 1);

        Assert.True(exit == 0, output);
        Assert.Contains("interrupting the current turn", output, StringComparison.Ordinal);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), $"attach --now took {clock.Elapsed}");
        Assert.Contains(fake.ReadLog(), r => r.Event == "sigint");
        await Eventually(() => files.ReadState() is { State: RunnerStatus.Waiting, LastTurn.Outcome: TurnOutcome.Interrupted }, "back to waiting");
        Assert.Equal(0, files.ReadState()!.ConsecutiveFailures);
        Assert.DoesNotContain(Log(files), e => (string?)e["event"] == "backoff");
        Assert.False(File.Exists(files.InterruptPath));
    }

    /// <summary>
    /// Regression (T-7 race): after `attach --now` interrupts a turn while more messages are queued, the runner leaves the
    /// session to attach instead of starting the next (long) turn first; the queued message runs after detach.
    /// </summary>
    [Fact]
    public async Task Attach_now_gets_the_session_even_with_messages_queued()
    {
        Script("dev-1", "claude", Exec("--as", "${TEAM_AGENT}", "ack", "--all"));
        var files = StartRunner("dev-1", "dev", "claude");
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Waiting, "runner waiting");
        await HumanSendsAsync("dev-1", "first message");
        await Eventually(() => files.ReadState() is { SessionCreated: true, State: RunnerStatus.Waiting }, "session created");

        Script("dev-1", "claude", Sleep(60_000));
        await HumanSendsAsync("dev-1", "a long job");
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Running && Starts().Count == 2, "long turn running");
        await HumanSendsAsync("dev-1", "queued during the long job");
        await Task.Delay(500);

        var clock = Stopwatch.StartNew();
        var (exit, output) = await AttachAsync("dev-1", now: true, sessionSeconds: 1);

        Assert.True(exit == 0, output);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), $"attach --now waited {clock.Elapsed}: the runner took the session back first");
        var events = Log(files).Where(e => (string?)e["kind"] == "runner").Select(e => (string)e["event"]!).ToList();
        var attached = events.IndexOf("attached");
        Assert.True(attached >= 0, string.Join(",", events));
        Assert.Equal(2, events.Take(attached).Count(e => e == "turn_start"));

        // The queued message is not lost: it runs right after detach, resuming the session.
        Script("dev-1", "claude", Exec("--as", "${TEAM_AGENT}", "ack", "--all"));
        await Eventually(() => Starts().Count(s => s.Argv.Contains("-p")) == 3, "queued message turn after detach", 20);
        var third = string.Join(' ', Starts().Where(s => s.Argv.Contains("-p")).ElementAt(2).Argv);
        Assert.Contains("queued during the long job", third, StringComparison.Ordinal);
    }

    /// <summary>
    /// T-12 item 8: messages that arrived during an attach and that the human handled (acked) in the attached session
    /// do not start a turn after detach: the runner re-reads which are still unacked ('batch_already_handled').
    /// </summary>
    [Fact]
    public async Task Messages_handled_during_an_attach_start_no_turn_after_detach()
    {
        Script("dev-1", "claude", Exec("--as", "${TEAM_AGENT}", "ack", "--all"));
        var files = StartRunner("dev-1", "dev", "claude");
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Waiting, "runner waiting");
        await HumanSendsAsync("dev-1", "first message");
        await Eventually(() => files.ReadState() is { SessionCreated: true, State: RunnerStatus.Waiting }, "session created");

        var attach = AttachAsync("dev-1", now: false, sessionSeconds: 5);
        await Eventually(() => Starts().Count == 2, "interactive CLI started");
        await HumanSendsAsync("dev-1", "handled while attached");
        await Eventually(() => Log(files).Any(e => (string?)e["event"] == "messages" && e["ids"]!.AsArray().Count > 0)
            && Log(files).Count(e => (string?)e["event"] == "messages") >= 2, "runner got the message, waiting for the session");
        // The human handles it in the attached session.
        Assert.Equal(0, (await h.TeamAsync(dir, "--as", "dev-1", "ack", "--all")).ExitCode);

        var (exit, output) = await attach;
        Assert.True(exit == 0, output);
        await Task.Delay(3000);
        Assert.Equal(2, Starts().Count); // the first turn and the attach: no turn for a handled message
        Assert.Contains(Log(files), e => (string?)e["event"] == "batch_already_handled");
    }

    /// <summary>`team attach` run in-process like the human would, with the FakeCli on PATH as the interactive CLI.</summary>
    private async Task<(int Exit, string Output)> AttachAsync(string agent, bool now, int sessionSeconds)
    {
        var output = new StringWriter();
        var home = Path.Combine(h.Home, ".agent-team");
        var env = h.Env(dir) with
        {
            Out = output,
            Error = output,
            Variables = new Dictionary<string, string?>
            {
                ["AGENT_TEAM_HOME"] = home,
                ["PATH"] = fake.PathVariable,
            },
            Processes = new EnvironmentHost(new ProcessHost(), new Dictionary<string, string>(fake.Environment)
            {
                ["FAKE_CLI_SLEEP_MS"] = (sessionSeconds * 1000).ToString(System.Globalization.CultureInfo.InvariantCulture),
            }),
        };
        string[] args = now ? ["--as", "human", "attach", agent, "--now"] : ["--as", "human", "attach", agent];
        var exit = await Task.Run(() => AgentTeam.Cli.CliApp.RunAsync(args, env));
        return (exit, output.ToString());
    }

    // ---- helpers -----------------------------------------------------------------------------------------------

    private RunnerFiles StartRunner(string name, string role, string cli, RunnerTimings? timings = null)
    {
        var agent = new AgentSpec { Name = name, Role = role, Cli = cli, Workdir = dir, Permissions = PermissionProfile.Edits };
        var files = RunnerFiles.For(Path.Combine(h.Home, ".agent-team"), projectId, name);
        var env = new Dictionary<string, string>(fake.Environment)
        {
            ["AGENT_TEAM_HOME"] = Path.Combine(h.Home, ".agent-team"),
            ["FAKE_CLI_SCRIPT"] = scripts,
            ["TEAM_EXE"] = TeamExecutable,
        };
        var loop = new RunnerLoop(new RunnerLoopOptions
        {
            Files = files,
            Agent = new RunnerAgent(projectId, h.ServerUrl, agent),
            Adapter = new WithEnvironment(Adapters.Find(cli)!, env),
            Host = new ProcessHost(),
            Connect = _ => Task.FromResult(TeamApiClient.Create(h.Env(dir), h.ServerUrl, h.Token(projectId, name))),
            TeamExecutable = TeamExecutable,
            CliExecutable = fake.ExecutablePath(cli),
            CliVersion = cli switch { "claude" => "2.1.341", "codex" => "0.178.0", _ => "1.0.117" },
            Timings = timings ?? Timings,
        });
        runners.Add((files, Task.Run(() => loop.RunAsync(CancellationToken.None))));
        return files;
    }

    private static string TeamExecutable =>
        Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "team.exe" : "team");

    /// <summary>The agent's turn: <paramref name="directives"/> first, then the recorded first turn of its CLI.</summary>
    private void Script(string agent, string cli, params string[] directives)
    {
        var recorded = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Recorded", $"{cli}-first-turn.jsonl"))
            .Where(l => l.Trim().Length > 0).ToList();
        // Keep the session line first: the fake finds the recorded session id in it.
        File.WriteAllLines(Path.Combine(scripts, agent + ".jsonl"), [recorded[0], .. directives, .. recorded.Skip(1)]);
    }

    private static string Exec(params string[] teamArgs) =>
        new JsonObject { ["fake"] = "exec", ["argv"] = new JsonArray([(JsonNode)"${TEAM_EXE}", .. teamArgs.Select(a => (JsonNode)a)]) }.ToJsonString();

    private static string Sleep(int ms) => new JsonObject { ["fake"] = "sleep", ["ms"] = ms }.ToJsonString();

    private static string Stderr(string text) => new JsonObject { ["fake"] = "stderr", ["text"] = text }.ToJsonString();

    private static string ExitWith(int code) => new JsonObject { ["fake"] = "exit", ["code"] = code }.ToJsonString();

    private List<FakeCliRecord> Starts() => fake.ReadLog().Where(r => r.Event == "start").ToList();

    private async Task HumanSendsAsync(string to, string body, params string[] extra)
    {
        var res = await h.TeamAsync(dir, ["--as", "human", "send", to, body, .. extra]);
        Assert.True(res.ExitCode == 0, res.Error);
    }

    private async Task<List<MessageDto>> InboxAsync(string agent) =>
        (await h.TeamAsync(dir, "--as", agent, "--json", "inbox")).Json<List<MessageDto>>();

    private async Task<AgentStatus> StatusAsync(string agent) =>
        (await h.TeamAsync(dir, "--json", "members")).Json<List<AgentDto>>().Single(a => a.Name == agent).Status;

    private static List<JsonObject> Log(RunnerFiles files) =>
        File.ReadAllLines(files.LogPath).Select(l => (JsonObject)JsonNode.Parse(l)!).ToList();

    private static async Task Eventually(Func<bool> condition, string what, int seconds = 15)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting for: {what}");
            await Task.Delay(25);
        }
    }

    private static async Task EventuallyAsync(Func<Task<bool>> condition, string what, int seconds = 15)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting for: {what}");
            await Task.Delay(25);
        }
    }

    /// <summary>Adds the test's variables (FakeCli log/script, AGENT_TEAM_HOME) to every invocation of the real adapter.</summary>
    private sealed class WithEnvironment(ICliAdapter inner, IReadOnlyDictionary<string, string> extra) : ICliAdapter
    {
        public string Cli => inner.Cli;
        public string ExecutableName => inner.ExecutableName;
        public Version MinimumVersion => inner.MinimumVersion;
        public bool SessionIdFromCli => inner.SessionIdFromCli;
        public string? SessionIdFrom(string stdoutLine) => inner.SessionIdFrom(stdoutLine);
        public IReadOnlyList<(string Field, string Message)> Validate(AgentSpec agent) => inner.Validate(agent);
        public Version? ParseVersion(string versionOutput) => inner.ParseVersion(versionOutput);
        public CliInvocation BuildTurn(TurnRequest request) => Add(inner.BuildTurn(request));
        public CliInvocation BuildAttach(TurnRequest request) => Add(inner.BuildAttach(request));
        public TurnReport Summarize(IReadOnlyList<string> stdout, IReadOnlyList<string> stderr, int exitCode) => inner.Summarize(stdout, stderr, exitCode);
        public string? Describe(string stdoutLine) => inner.Describe(stdoutLine);

        private CliInvocation Add(CliInvocation invocation)
        {
            var env = new Dictionary<string, string>(invocation.Environment);
            foreach (var (key, value) in extra)
            {
                env[key] = value;
            }

            return invocation with { Environment = env };
        }
    }
}
