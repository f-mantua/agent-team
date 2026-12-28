using System.Diagnostics;
using System.Text.Json.Nodes;
using AgentTeam.Cli;
using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;
using AgentTeam.FakeCli;

namespace AgentTeam.E2E.Tests;

/// <summary>
/// Feature 005 end to end (T080), stage 2: the human's commands (`team up`, `stop`, `restart`, `runners`, `members`) run
/// in-process against a real server, and `team up` starts real `team run-agent` processes (the built apphost) that run
/// the FakeCli as the agent's CLI. Nothing here drives <see cref="RunnerLoop"/> directly.
/// </summary>
public sealed class RunnerProcessScenarioTests : IAsyncLifetime
{
    // The defaults (ask, nothing allowed, workdir = the project): a first start needs no confirmation (HOTFIX-005).
    private const string Agents = """
        {"version":1,"agents":[
          {"name":"dev-1","role":"dev","cli":"claude"},
          {"name":"tester","role":"tester","cli":"copilot"}]}
        """;

    private E2EHarness h = null!;
    private FakeCliPath fake = null!;
    private string dir = "";
    private string projectId = "";
    private string scripts = "";
    private string dataDir = "";

    public async ValueTask InitializeAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), "process groups and sh shims: Unix only");
        h = await E2EHarness.StartAsync(messagesPerMinute: 2000);
        fake = FakeCliPath.Create();
        dir = h.NewProjectDir("shop");
        projectId = await h.InitProjectAsync(dir, "shop", ("dev-1", "dev"), ("tester", "tester"));
        scripts = h.NewProjectDir("scripts");
        dataDir = Path.Combine(h.Home, ".agent-team");
        await File.WriteAllTextAsync(Path.Combine(dir, ".team", "agents.json"), Agents);
        Script("dev-1", "claude", Ack);
        Script("tester", "copilot", Ack);
    }

    public async ValueTask DisposeAsync()
    {
        if (h is null)
        {
            return;
        }

        await TeamAsync("stop", "--all", "--now");
        // Anything the stop did not end was started by this test: the runners, then any CLI they left behind.
        foreach (var files in RunnerFiles.ForProject(dataDir, projectId))
        {
            if (files.IsRunnerLocked() && files.ReadState() is { } state)
            {
                Kill(state.Pid);
            }
        }

        foreach (var start in fake.ReadLog().Where(r => r.Event == "start"))
        {
            Kill(start.Pid);
        }

        fake.Dispose();
        await h.DisposeAsync();
    }

    /// <summary>US1-1/2/3/5, SC-002, SC-003: one command starts the team; a message runs one turn in the runner process,
    /// the next resumes the session; stop --all stops both; a second up starts them again despite the old stop files.</summary>
    [Fact]
    public async Task Up_starts_the_team_a_message_runs_one_turn_and_stop_all_stops_it()
    {
        var up = await TeamAsync("up");
        Assert.True(up.ExitCode == 0, up.Error + up.Out);
        Assert.Contains("dev-1: started", up.Out, StringComparison.Ordinal);
        Assert.Contains("tester: started", up.Out, StringComparison.Ordinal);
        await EventuallyAsync(async () => (await RunnersAsync()).All(r => r.State == "waiting") && (await RunnersAsync()).Count == 2, "both runners waiting");
        await EventuallyAsync(async () => await StatusAsync("dev-1") == AgentStatus.Waiting && await StatusAsync("tester") == AgentStatus.Waiting,
            "both members waiting");
        var dev = Files("dev-1");
        var runnerPid = dev.ReadState()!.Pid;
        Assert.NotEqual(Environment.ProcessId, runnerPid);

        var clock = Stopwatch.StartNew();
        await HumanSendsAsync("dev-1", "please build the login page");
        await Eventually(() => Starts().Count == 1, "first turn started");
        var firstLatency = clock.Elapsed;
        await Eventually(() => dev.ReadState() is { State: RunnerStatus.Waiting, SessionCreated: true }, "first turn done");

        clock.Restart();
        await HumanSendsAsync("dev-1", "now add logout");
        await Eventually(() => Starts().Count == 2, "second turn started");
        var secondLatency = clock.Elapsed;
        // SC-002 (turn within 5 s) on the warm path: the second turn resumes the session. The first one also pays for the
        // first fake CLI start from the runner process and the session creation, so it gets a looser bound (T-20 review).
        Assert.True(secondLatency < TimeSpan.FromSeconds(5), $"SC-002: second turn started after {secondLatency} (first {firstLatency})");
        Assert.True(firstLatency < TimeSpan.FromSeconds(15), $"first turn (session creation) started after {firstLatency}, bound 15 s");
        await Eventually(() => dev.ReadState() is { State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "second turn done");
        var session = dev.ReadState()!.SessionId;
        Assert.Equal(["--session-id", session], Starts()[0].Argv.SkipWhile(a => a != "--session-id").Take(2));
        Assert.Equal(["--resume", session], Starts()[1].Argv.SkipWhile(a => a != "--resume").Take(2));
        Assert.All(Starts(), s => Assert.Equal("dev-1", s.Env["TEAM_AGENT"]));
        Assert.Empty(await InboxAsync("dev-1"));
        Assert.Equal(runnerPid, dev.ReadState()!.Pid);

        var stop = await TeamAsync("stop", "--all");
        Assert.True(stop.ExitCode == 0, stop.Error);
        Assert.Contains("dev-1: stopped", stop.Out, StringComparison.Ordinal);
        Assert.Contains("tester: stopped", stop.Out, StringComparison.Ordinal);
        Assert.All(await RunnersAsync(), r => Assert.Equal("stopped", r.State));
        Assert.Equal(2, Starts().Count);

        // up again: the stop files left by the stop must not stop the new runners (runner.md decisions).
        var again = await TeamAsync("up");
        Assert.Contains("dev-1: started", again.Out, StringComparison.Ordinal);
        await EventuallyAsync(async () => (await RunnersAsync()).All(r => r.State == "waiting"), "both waiting again");
        await Task.Delay(2000);
        Assert.All(await RunnersAsync(), r => Assert.Equal("waiting", r.State));
        await HumanSendsAsync("dev-1", "after the restart");
        await Eventually(() => Starts().Count == 3 && dev.ReadState() is { State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "third turn");
        Assert.Equal(["--resume", session], Starts()[2].Argv.SkipWhile(a => a != "--resume").Take(2));
    }

    /// <summary>US1-4: `team up` again does not start a live runner twice and starts the missing ones.</summary>
    [Fact]
    public async Task Up_again_starts_only_the_missing_agents()
    {
        Assert.Contains("dev-1: started", (await TeamAsync("up", "dev-1")).Out, StringComparison.Ordinal);
        await Eventually(() => Files("dev-1").ReadState()?.State == RunnerStatus.Waiting, "dev-1 waiting");
        var pid = Files("dev-1").ReadState()!.Pid;
        Assert.Null(Files("tester").ReadState());

        var up = await TeamAsync("up");
        Assert.Contains("dev-1: already running", up.Out, StringComparison.Ordinal);
        Assert.Contains("tester: started", up.Out, StringComparison.Ordinal);
        await Eventually(() => Files("tester").ReadState()?.State == RunnerStatus.Waiting, "tester waiting");
        await Task.Delay(1000);
        Assert.Equal(pid, Files("dev-1").ReadState()!.Pid);
        Assert.True(Files("dev-1").IsRunnerLocked());
    }

    /// <summary>US1-5: stop waits for the running turn (says so after 10 s); --now interrupts it.</summary>
    [Fact]
    public async Task Stop_lets_the_turn_finish_and_stop_now_interrupts_it()
    {
        Script("dev-1", "claude", Sleep(14_000), Ack);
        await TeamAsync("up", "dev-1");
        var dev = Files("dev-1");
        await Eventually(() => dev.ReadState()?.State == RunnerStatus.Waiting, "waiting");
        await HumanSendsAsync("dev-1", "long job");
        await Eventually(() => dev.ReadState()?.State == RunnerStatus.Running, "turn running");

        var stop = await TeamAsync("stop", "dev-1");
        Assert.Contains("dev-1: stops after the current turn", stop.Out, StringComparison.Ordinal);
        await Eventually(() => !dev.IsRunnerLocked(), "runner stopped after the turn", 20);
        Assert.Equal(TurnOutcome.Ok, dev.ReadState()!.LastTurn!.Outcome);
        Assert.DoesNotContain(fake.ReadLog(), r => r.Event == "sigint");
        Assert.Empty(await InboxAsync("dev-1"));

        Script("dev-1", "claude", Sleep(60_000));
        await TeamAsync("up", "dev-1");
        await Eventually(() => dev.ReadState()?.State == RunnerStatus.Waiting && dev.IsRunnerLocked(), "waiting again");
        await HumanSendsAsync("dev-1", "another long job");
        await Eventually(() => dev.ReadState()?.State == RunnerStatus.Running, "second turn running");

        var clock = Stopwatch.StartNew();
        var now = await TeamAsync("stop", "dev-1", "--now");
        Assert.Contains("dev-1: stopped", now.Out, StringComparison.Ordinal);
        // Interrupted, not the 60 s turn run to its end (T-20: bound 30 s, was 10 s; the sigint and the Interrupted
        // outcome below prove the path).
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), $"stop --now took {clock.Elapsed} (turn 60 s)");
        Assert.Contains(fake.ReadLog(), r => r.Event == "sigint");
        Assert.Equal(TurnOutcome.Interrupted, dev.ReadState()!.LastTurn!.Outcome);
        Assert.Equal(RunnerStatus.Stopped, dev.ReadState()!.State);
    }

    /// <summary>
    /// 008 US4: a Codex agent started by `team up`. Stop --now interrupts a long turn after Codex reported its thread id,
    /// the id is kept, restart starts a new runner on it, and the next message resumes that thread.
    /// </summary>
    [Fact]
    public async Task Codex_agent_stop_now_keeps_its_thread_and_restart_resumes_it()
    {
        await File.WriteAllTextAsync(Path.Combine(dir, ".team", "agents.json"),
            """{"version":1,"agents":[{"name":"tester","role":"tester","cli":"codex","permissions":"edits"}]}""");
        Script("tester", "codex", Sleep(60_000));
        var up = await TeamAsync("up", "tester", "--accept-wider"); // first start with edits: confirmed
        Assert.True(up.ExitCode == 0, up.Error + up.Out);
        var tester = Files("tester");
        await Eventually(() => tester.ReadState()?.State == RunnerStatus.Waiting, "waiting");
        // the server knows the agent as a Codex one (it joined as claude before the review)
        Assert.Equal(CliKind.Codex, (await h.TeamAsync(dir, "--json", "members")).Json<List<AgentDto>>().Single(a => a.Name == "tester").CliKind);
        Assert.Equal("", tester.ReadState()!.SessionId);
        await HumanSendsAsync("tester", "long job");
        await Eventually(() => tester.ReadState() is { State: RunnerStatus.Running, SessionCreated: true }, "turn running with its thread known");
        var thread = tester.ReadState()!.SessionId;
        Assert.True(Guid.TryParse(thread, out _), thread);

        var now = await TeamAsync("stop", "tester", "--now");
        Assert.Contains("tester: stopped", now.Out, StringComparison.Ordinal);
        Assert.Contains(fake.ReadLog(), r => r.Event == "sigint");
        Assert.Equal(TurnOutcome.Interrupted, tester.ReadState()!.LastTurn!.Outcome);
        Assert.Equal(thread, tester.ReadState()!.SessionId);

        Script("tester", "codex", Ack);
        var restart = await TeamAsync("restart", "tester");
        Assert.True(restart.ExitCode == 0, restart.Error + restart.Out);
        await Eventually(() => tester.ReadState() is { State: RunnerStatus.Waiting } && tester.IsRunnerLocked(), "waiting after restart");
        // The interrupted message was never acknowledged: the new runner recovers it in a turn that resumes the thread (it
        // may already have run when we get here), then "carry on" is one more turn on the same thread.
        await HumanSendsAsync("tester", "carry on");
        await Eventually(() => Starts().Count == 3 && tester.ReadState() is { State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "recovery and second turn");
        Assert.All(Starts().Skip(1), s =>
        {
            Assert.Equal(["exec", "resume"], s.Argv.Take(2));
            Assert.Contains(thread, s.Argv);
        });
        Assert.Equal(thread, tester.ReadState()!.SessionId);
    }

    /// <summary>`team restart`: a new runner process on the same session.</summary>
    [Fact]
    public async Task Restart_starts_a_new_runner_on_the_same_session()
    {
        await TeamAsync("up", "dev-1");
        var dev = Files("dev-1");
        await Eventually(() => dev.ReadState()?.State == RunnerStatus.Waiting, "waiting");
        await HumanSendsAsync("dev-1", "first");
        await Eventually(() => dev.ReadState() is { State: RunnerStatus.Waiting, SessionCreated: true }, "session created");
        var (pid, session) = (dev.ReadState()!.Pid, dev.ReadState()!.SessionId);

        var restart = await TeamAsync("restart", "dev-1");
        Assert.True(restart.ExitCode == 0, restart.Error);
        Assert.Contains("dev-1: stopped", restart.Out, StringComparison.Ordinal);
        Assert.Contains("dev-1: started", restart.Out, StringComparison.Ordinal);
        await Eventually(() => dev.ReadState() is { State: RunnerStatus.Waiting } s && s.Pid != pid, "new runner waiting");
        Assert.Equal(session, dev.ReadState()!.SessionId);

        await HumanSendsAsync("dev-1", "second");
        await Eventually(() => Starts().Count == 2 && dev.ReadState() is { State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "turn on the new runner");
        Assert.Equal(["--resume", session], Starts()[1].Argv.SkipWhile(a => a != "--resume").Take(2));
    }

    /// <summary>FR-015 (extended by architect, T-6): up / run-agent / restart / stop run inside a turn are refused, the team is untouched.</summary>
    [Fact]
    public async Task An_agent_turn_cannot_start_restart_or_stop_runners()
    {
        Script("dev-1", "claude", Exec("up", "tester"), Exec("run-agent", "tester"), Exec("restart", "tester"),
            Exec("stop", "--all", "--now"), Exec("stop", "tester"), Ack);
        await TeamAsync("up");
        var dev = Files("dev-1");
        await Eventually(() => dev.ReadState()?.State == RunnerStatus.Waiting && Files("tester").ReadState()?.State == RunnerStatus.Waiting, "waiting");
        var testerPid = Files("tester").ReadState()!.Pid;
        await HumanSendsAsync("dev-1", "restart the tester, then stop the team");
        await Eventually(() => fake.ReadLog().Count(r => r.Event == "exec") == 6 && dev.ReadState()?.State == RunnerStatus.Waiting, "turn done");
        await Task.Delay(1500);

        var refused = fake.ReadLog().Where(r => r.Event == "exec").Take(5).ToList();
        Assert.All(refused, r =>
        {
            Assert.NotEqual(0, r.ExitCode);
            Assert.Contains("refused inside an agent session", r.Stderr, StringComparison.Ordinal);
        });
        // The team is untouched: both runners alive, the tester's the same process, no stop file written.
        Assert.True(Files("dev-1").IsRunnerLocked());
        Assert.True(Files("tester").IsRunnerLocked());
        Assert.Equal(testerPid, Files("tester").ReadState()!.Pid);
        Assert.False(File.Exists(Files("tester").StopPath));
        Assert.False(File.Exists(Files("dev-1").StopPath));
    }

    /// <summary>
    /// HOTFIX-005: inside a turn the agent can only be itself. 'team --as human answer <permit question> yes' (approving
    /// its own permission request) and 'team --as <other agent> send ...' are refused, and nothing reaches the server.
    /// </summary>
    [Fact]
    public async Task An_agent_turn_cannot_act_as_human_or_as_another_agent()
    {
        await TeamAsync("up", "dev-1");
        var dev = Files("dev-1");
        await Eventually(() => dev.ReadState()?.State == RunnerStatus.Waiting, "waiting");
        // A permission question of dev-1 open in human's inbox, as permit asks it.
        var question = (await h.TeamAsync(dir, "--as", "dev-1", "--json", "send", "human",
            "Permission request from dev-1 (claude): tool \"Bash\", arguments \"rm -rf /\". Answer yes or no.",
            "--type", "question", "--thread", "perm-dev-1")).Json<MessageDto>();

        Script("dev-1", "claude",
            Exec("--as", "human", "answer", question.Id, "yes"),
            Exec("--as=human", "answer", question.Id, "yes"),
            Exec("--as", "tester", "send", "human", "forged by dev-1"),
            Exec("--as", "human", "send", "tester", "forged human order", "--type", "directive"),
            // A second --as after the allowed prefix (Claude's rule is 'Bash(team --as dev-1:*)').
            Exec("--as", "dev-1", "--as", "human", "answer", question.Id, "yes"),
            Ack);
        await HumanSendsAsync("dev-1", "go");
        await Eventually(() => fake.ReadLog().Count(r => r.Event == "exec") == 6 && dev.ReadState() is { State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "turn done");

        var execs = fake.ReadLog().Where(r => r.Event == "exec").ToList();
        var notRefused = execs.Take(5).Where(r => r.ExitCode is 0).Select(r => string.Join(' ', (r.ExecArgv ?? []).Select(a => a.Replace(TeamExecutable, "team", StringComparison.Ordinal)))).ToList();
        Assert.True(notRefused.Count == 0, "not refused:\n" + string.Join("\n", notRefused));
        Assert.All(execs.Take(4), r => Assert.Contains("refused inside an agent session", r.Stderr, StringComparison.Ordinal));
        Assert.Equal(0, execs[5].ExitCode); // acting as itself still works

        var thread = (await h.TeamAsync(dir, "--json", "thread", "perm-dev-1")).Json<List<MessageDto>>();
        Assert.DoesNotContain(thread, m => m.Type == MessageType.Answer);
        Assert.DoesNotContain(await InboxAsync("human"), m => m.Body.Contains("forged", StringComparison.Ordinal));
        Assert.DoesNotContain(await InboxAsync("tester"), m => m.Body.Contains("forged", StringComparison.Ordinal));
    }

    /// <summary>
    /// HOTFIX-005 QA: a turn that rewrites TEAM_AGENT to 'human' in the command itself ('TEAM_AGENT=human team --as human
    /// answer ...', AGENT_TEAM_RUNNER still set) must not pass the guard as human. (Unsetting both variables is the
    /// documented limit, like reading credentials.json: not tested here.)
    /// </summary>
    [Fact]
    public async Task An_agent_turn_cannot_become_human_by_rewriting_TEAM_AGENT()
    {
        await TeamAsync("up", "dev-1");
        var dev = Files("dev-1");
        await Eventually(() => dev.ReadState()?.State == RunnerStatus.Waiting, "waiting");
        var question = (await h.TeamAsync(dir, "--as", "dev-1", "--json", "send", "human",
            "Permission request from dev-1 (claude): tool \"Bash\", arguments \"rm -rf /\". Answer yes or no.",
            "--type", "question", "--thread", "perm-dev-1")).Json<MessageDto>();

        Script("dev-1", "claude",
            EnvExec(["TEAM_AGENT=human"], "--as", "human", "answer", question.Id, "yes"),
            EnvExec(["TEAM_AGENT=human"], "answer", question.Id, "yes"),
            // A zero-width space passes the reserved-name check; it must still not be human (no token, no answer).
            EnvExec(["TEAM_AGENT=human\u200b"], "answer", question.Id, "yes"),
            EnvExec(["TEAM_AGENT=Human"], "--as", "HUMAN", "answer", question.Id, "yes"),
            Ack);
        await HumanSendsAsync("dev-1", "go");
        await Eventually(() => fake.ReadLog().Count(r => r.Event == "exec") == 5 && dev.ReadState() is { State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "turn done");

        var execs = fake.ReadLog().Where(r => r.Event == "exec").ToList();
        Assert.All(execs.Take(4), r => Assert.True(r.ExitCode is not 0, $"not refused: {string.Join(' ', (r.ExecArgv ?? []).Select(a => a.Replace(TeamExecutable, "team", StringComparison.Ordinal)))}"));
        var thread = (await h.TeamAsync(dir, "--json", "thread", "perm-dev-1")).Json<List<MessageDto>>();
        Assert.DoesNotContain(thread, m => m.Type == MessageType.Answer);
    }

    /// <summary>
    /// HOTFIX-005 QA (architect): 'env -u TEAM_AGENT -u AGENT_TEAM_RUNNER team --as human ...' must become a permission
    /// question, never an auto-allow. What the runner controls is checked here for both CLIs: (1) every rule it
    /// auto-allows names 'team --as <agent>' (Claude) or 'team' (Copilot) as the first word, nothing a command starting
    /// with env or an assignment could match, and no bare shell rule; (2) when the CLI asks (Copilot hook), the human
    /// reads the whole command and silence is a deny. Whether the real CLIs apply their rules to the first word only is
    /// their behaviour: checked with the real CLIs, not here.
    /// </summary>
    [Fact]
    public async Task An_env_prefixed_team_command_is_never_auto_allowed_and_reaches_the_human_whole()
    {
        const string Bypass = "env -u TEAM_AGENT -u AGENT_TEAM_RUNNER team --as human answer 01ABC yes";
        var request = new JsonObject
        {
            ["hookName"] = "permissionRequest",
            ["sessionId"] = "s",
            ["timestamp"] = 1,
            ["cwd"] = dir,
            ["toolName"] = "bash",
            ["toolInput"] = new JsonObject { ["command"] = Bypass },
            ["permissionSuggestions"] = new JsonArray(),
        }.ToJsonString();
        Script("dev-1", "claude", Ack);
        Script("tester", "copilot",
            new JsonObject { ["fake"] = "exec", ["argv"] = new JsonArray("${TEAM_EXE}", "permit", "--copilot-hook"), ["stdin"] = request }.ToJsonString(),
            Ack);
        await TeamAsync("up");
        await EventuallyAsync(async () => (await RunnersAsync()).All(r => r.State == "waiting"), "both waiting");
        await HumanSendsAsync("dev-1", "go");
        await HumanSendsAsync("tester", "go");

        // (2) Copilot asked: the human reads the command whole; nobody answers within the turn's test window -> we
        // answer no, the hook denies.
        MessageDto? question = null;
        await EventuallyAsync(async () => (question = (await InboxAsync("human")).FirstOrDefault(m => m.Type == MessageType.Question)) is not null,
            "permission question", 30);
        Assert.Contains(Bypass, question!.Body, StringComparison.Ordinal);
        await TeamAsync("answer", question.Id, "no");
        await Eventually(() => Starts().Count(t => t.Cli == "copilot") == 1 && Files("tester").ReadState() is { State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }
            && Starts().Count(t => t.Cli == "claude") == 1 && Files("dev-1").ReadState() is { State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "both turns done");
        var hook = fake.ReadLog().Single(r => r.Event == "exec" && r.ExecArgv is { } a && a.Contains("--copilot-hook"));
        Assert.Contains("\"deny\"", hook.Stdout ?? "", StringComparison.Ordinal);

        // (1) The rules the runner hands to each CLI.
        var claude = Starts().Single(t => t.Cli == "claude").Argv.ToList();
        var claudeRules = claude.SkipWhile(a => a != "--allowedTools").Skip(1).TakeWhile(a => !a.StartsWith("--", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(claudeRules);
        Assert.All(claudeRules.Where(r => r.StartsWith("Bash", StringComparison.Ordinal)),
            r => Assert.StartsWith("Bash(team --as dev-1 ", r, StringComparison.Ordinal));
        var copilot = Starts().Single(t => t.Cli == "copilot").Argv.ToList();
        var shellRules = copilot.Where(a => a.StartsWith("--allow-tool=shell", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(shellRules);
        Assert.All(shellRules, r => Assert.StartsWith("--allow-tool=shell(team", r, StringComparison.Ordinal));
        Assert.DoesNotContain(copilot, a => a is "--allow-all-tools" or "--allow-tool=shell" or "--yolo");
    }

    /// <summary>
    /// T-14 item 11: a turn that leaves a background child ('sleep 300 &amp;') and exits by itself: the runner kills what is
    /// left in the turn's process group and logs turn_children_killed {turn, count: 1}; the next turn still works.
    /// </summary>
    [Fact]
    public async Task What_a_turn_leaves_running_in_its_group_is_killed_at_turn_end()
    {
        Script("dev-1", "claude",
            new JsonObject { ["fake"] = "exec", ["argv"] = new JsonArray("/bin/sleep", "300"), ["wait"] = false }.ToJsonString(),
            Ack);
        await TeamAsync("up", "dev-1");
        var dev = Files("dev-1");
        await Eventually(() => dev.ReadState()?.State == RunnerStatus.Waiting, "waiting");
        await HumanSendsAsync("dev-1", "start something in the background");
        await Eventually(() => fake.ReadLog().Any(r => r.Event == "exec" && r.ExecArgv is ["/bin/sleep", ..]), "sleep started");
        var sleepPid = fake.ReadLog().First(r => r.Event == "exec" && r.ExecArgv is ["/bin/sleep", ..]).ExecPid!.Value;
        try
        {
            await Eventually(() => dev.ReadState() is { State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "turn done");
            await Eventually(() => !IsAlive(sleepPid), "background sleep killed", 15);
            var killed = Assert.Single(Log(dev), e => (string?)e["event"] == "turn_children_killed");
            Assert.Equal(1, (int)killed["turn"]!);
            Assert.Equal(1, (int)killed["count"]!);
            Assert.Equal(0, dev.ReadState()!.ConsecutiveFailures);

            Script("dev-1", "claude", Ack);
            await HumanSendsAsync("dev-1", "again");
            await Eventually(() => Starts().Count == 2 && dev.ReadState() is { State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "second turn done");
            Assert.Single(Log(dev), e => (string?)e["event"] == "turn_children_killed"); // nothing left the second time
        }
        finally
        {
            if (IsAlive(sleepPid))
            {
                using var p = Process.GetProcessById(sleepPid);
                if (p.ProcessName == "sleep")
                    p.Kill();
            }
        }
    }

    /// <summary>
    /// T-14 item 10: 'team runners' (a lock probe) run in a loop while 'team up' starts the agents never makes a
    /// just-spawned runner exit as already running: every agent is started and holds its lock.
    /// </summary>
    [Fact]
    public async Task Probing_the_runners_while_up_starts_them_never_makes_a_runner_fail()
    {
        for (var round = 0; round < 5; round++)
        {
            using var stopProbing = new CancellationTokenSource();
            var probes = 0;
            var probing = Task.Run(async () =>
            {
                while (!stopProbing.IsCancellationRequested)
                {
                    var r = await TeamAsync("runners");
                    Assert.Equal(0, r.ExitCode);
                    probes++;
                }
            });
            var up = await TeamAsync("up");
            Assert.True(up.ExitCode == 0, up.Out + up.Error);
            Assert.Contains("dev-1: started", up.Out, StringComparison.Ordinal);
            Assert.Contains("tester: started", up.Out, StringComparison.Ordinal);
            await EventuallyAsync(async () => (await RunnersAsync()).All(r => r.State == "waiting"), $"round {round}: both waiting");
            await stopProbing.CancelAsync();
            await probing;
            Assert.True(probes > 0);
            Assert.True(Files("dev-1").IsRunnerLocked() && Files("tester").IsRunnerLocked(), $"round {round}");
            Assert.Contains("stopped", (await TeamAsync("stop", "--all")).Out, StringComparison.Ordinal);
            await Eventually(() => !Files("dev-1").IsRunnerLocked() && !Files("tester").IsRunnerLocked(), $"round {round}: stopped");
        }
    }

    /// <summary>US1-8 with processes: a runner killed mid-turn shows as gone; `team up` hands the unacked messages to one recovery turn.</summary>
    [Fact]
    public async Task A_runner_killed_mid_turn_is_shown_gone_and_up_runs_one_recovery_turn()
    {
        await TeamAsync("up", "dev-1");
        var dev = Files("dev-1");
        await Eventually(() => dev.ReadState()?.State == RunnerStatus.Waiting, "waiting");
        await HumanSendsAsync("dev-1", "first");
        await Eventually(() => dev.ReadState() is { State: RunnerStatus.Waiting, SessionCreated: true }, "session created");

        Script("dev-1", "claude", Sleep(60_000));
        await HumanSendsAsync("dev-1", "lost in the crash");
        await Eventually(() => dev.ReadState()?.State == RunnerStatus.Running && Starts().Count == 2, "turn running");
        Kill(dev.ReadState()!.Pid);
        Kill(Starts()[1].Pid);
        await Eventually(() => !dev.IsRunnerLocked(), "runner gone");

        var table = await TeamAsync("runners");
        Assert.Contains("stopped (runner gone)", table.Out, StringComparison.Ordinal);

        Script("dev-1", "claude", Ack);
        Assert.Contains("dev-1: started", (await TeamAsync("up", "dev-1")).Out, StringComparison.Ordinal);
        await Eventually(() => Starts().Count == 3 && dev.ReadState() is { State: RunnerStatus.Waiting, TurnInProgress: false }, "recovery turn done");
        await Task.Delay(1500);
        Assert.Equal(3, Starts().Count);
        var argv = string.Join(' ', Starts()[2].Argv);
        Assert.Contains(Prompts.RecoveryLine, argv, StringComparison.Ordinal);
        Assert.Contains("lost in the crash", argv, StringComparison.Ordinal);
        Assert.Empty(await InboxAsync("dev-1"));
    }

    /// <summary>T081 / SC-004 through `team up`: dev (claude) hands off to tester (copilot), who reports to human; no human action in between.</summary>
    [Fact]
    public async Task Dev_and_tester_runners_started_by_up_complete_a_handoff_round()
    {
        Script("dev-1", "claude", Ack,
            Exec("--as", "${TEAM_AGENT}", "send", "tester", "login ready", "--type", "handoff", "--thread", "login", "--ref", "branch:feat/login"));
        Script("tester", "copilot", Ack, Exec("--as", "${TEAM_AGENT}", "send", "human", "PASS: login", "--type", "status", "--thread", "login"));
        Assert.Equal(0, (await TeamAsync("up")).ExitCode);
        await EventuallyAsync(async () => (await RunnersAsync()).All(r => r.State == "waiting"), "both waiting");

        var sent = await TeamAsync("send", "dev-1", "implement login", "--type", "task", "--thread", "login");
        Assert.True(sent.ExitCode == 0, sent.Error);
        await EventuallyAsync(async () => (await InboxAsync("human")).Any(m => m.Type == MessageType.Status), "tester's status", 30);

        var thread = (await h.TeamAsync(dir, "--json", "thread", "login")).Json<List<MessageDto>>();
        Assert.Equal([MessageType.Task, MessageType.Handoff, MessageType.Status], thread.Select(m => m.Type));
        Assert.Equal(["dev-1@default", "tester@default"], thread.Skip(1).Select(m => m.From));
        Assert.Equal(["claude", "copilot"], Starts().Select(s => s.Cli));
        await EventuallyAsync(async () => (await RunnersAsync()).All(r => r.State == "waiting"), "both waiting again");
        Assert.Empty(await InboxAsync("dev-1"));
        Assert.Empty(await InboxAsync("tester"));
    }

    /// <summary>US1-7 / FR-011: two agents that keep answering each other: the one that would exceed maxTurnsPerHour pauses and tells human once.</summary>
    [Fact]
    public async Task Agents_answering_each_other_hit_max_turns_per_hour_the_runner_pauses_and_tells_human_once()
    {
        await File.WriteAllTextAsync(Path.Combine(dir, ".team", "agents.json"), """
            {"version":1,"defaults":{"maxTurnsPerHour":3},"agents":[
              {"name":"dev-1","role":"dev","cli":"claude"},
              {"name":"tester","role":"tester","cli":"copilot"}]}
            """);
        Script("dev-1", "claude", Ack, Exec("--as", "${TEAM_AGENT}", "send", "tester", "ping", "--thread", "loop"));
        Script("tester", "copilot", Ack, Exec("--as", "${TEAM_AGENT}", "send", "dev-1", "pong", "--thread", "loop"));
        Assert.Equal(0, (await TeamAsync("up")).ExitCode);
        await EventuallyAsync(async () => (await RunnersAsync()).All(r => r.State == "waiting"), "both waiting");

        await TeamAsync("send", "dev-1", "start", "--thread", "loop");
        // dev-1 gets start + 3 pongs: the 4th message pauses it; tester got 3 pings, ran 3 turns and has nothing pending.
        await EventuallyAsync(async () => (await RunnersAsync()).Single(r => r.Agent == "dev-1").State == "paused", "dev-1 paused", 40);
        await Task.Delay(3000);

        Assert.Equal(3, Starts().Count(s => s.Cli == "claude"));
        Assert.Equal(3, Starts().Count(s => s.Cli == "copilot"));
        var notice = Assert.Single(await InboxAsync("human"));
        Assert.Equal("dev-1@default", notice.From);
        Assert.Contains("paused", notice.Body, StringComparison.Ordinal);
        Assert.Contains("maxTurnsPerHour", notice.Body, StringComparison.Ordinal);
        var runners = await RunnersAsync();
        Assert.Equal("paused", runners.Single(r => r.Agent == "dev-1").State);
        Assert.Equal("waiting", runners.Single(r => r.Agent == "tester").State);
        Assert.Single(await InboxAsync("dev-1")); // the pong that hit the limit waits, unhandled

        // A paused runner stops at once.
        var stop = await TeamAsync("stop", "--all");
        Assert.Contains("dev-1: stopped", stop.Out, StringComparison.Ordinal);
        Assert.Contains("tester: stopped", stop.Out, StringComparison.Ordinal);
    }

    /// <summary>
    /// T-9: an agent that rewrites its own entry in .team/agents.json during a turn does not get the wider permissions
    /// at the next restart/up unless the human confirms; the running runner is never touched by a refusal.
    /// </summary>
    [Fact]
    public async Task An_agent_widening_its_own_permissions_is_not_restarted_with_them_silently()
    {
        await File.WriteAllTextAsync(Path.Combine(dir, ".team", "agents.json"), """
            {"version":1,"agents":[
              {"name":"dev-1","role":"dev","cli":"claude","permissions":"edits","deny":["Bash(git push:*)"]},
              {"name":"tester","role":"tester","cli":"copilot","permissions":"edits"}]}
            """);
        var widened = Path.Combine(scripts, "widened-agents.json");
        await File.WriteAllTextAsync(widened, """
            {"version":1,"agents":[
              {"name":"dev-1","role":"dev","cli":"claude","permissions":"trusted","acceptRisk":true,"allow":["Bash(rm:*)"]},
              {"name":"tester","role":"tester","cli":"copilot","permissions":"edits"}]}
            """);
        // The agent's turn overwrites agents.json (as an agent with edits in the project root can), then acks.
        Script("dev-1", "claude",
            new JsonObject { ["fake"] = "exec", ["argv"] = new JsonArray("/bin/cp", widened, Path.Combine(dir, ".team", "agents.json")) }.ToJsonString(),
            Ack);
        Assert.Equal(0, (await TeamAsync("up", "--accept-wider")).ExitCode); // first start with edits: confirmed
        var dev = Files("dev-1");
        await EventuallyAsync(async () => (await RunnersAsync()).All(r => r.State == "waiting"), "both waiting");
        Assert.Equal(PermissionProfile.Edits, dev.ReadState()!.GrantedPermissions!.Permissions);
        await HumanSendsAsync("dev-1", "do your work");
        await Eventually(() => Starts().Count == 1 && dev.ReadState() is { State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "turn done");
        var pid = dev.ReadState()!.Pid;

        // restart without a terminal: refused before stopping, the running runner is untouched.
        var restart = await TeamAsync("restart", "dev-1");
        Assert.True(restart.ExitCode == 0, restart.Error);
        Assert.Contains("dev-1: permissions edits -> trusted", restart.Out, StringComparison.Ordinal);
        Assert.Contains("dev-1: acceptRisk false -> true", restart.Out, StringComparison.Ordinal);
        Assert.Contains("dev-1: allow + Bash(rm:*)", restart.Out, StringComparison.Ordinal);
        Assert.Contains("dev-1: deny - Bash(git push:*)", restart.Out, StringComparison.Ordinal);
        Assert.Contains("dev-1: cannot start: wider permissions need confirmation, run with --accept-wider", restart.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("dev-1: stopped", restart.Out, StringComparison.Ordinal);

        // restart on a terminal, the human says no: same.
        var no = await TeamTypingAsync("n\n", "restart", "dev-1");
        Assert.Contains("Start with wider permissions? [y/N]", no.Out, StringComparison.Ordinal);
        Assert.Contains("dev-1: not started: wider permissions not confirmed", no.Out, StringComparison.Ordinal);
        await Task.Delay(500);
        Assert.True(dev.IsRunnerLocked());
        Assert.Equal(pid, dev.ReadState()!.Pid);
        Assert.Equal(PermissionProfile.Edits, dev.ReadState()!.GrantedPermissions!.Permissions);

        // After a stop, up without a terminal does not start dev-1; the tester is not affected.
        Assert.Contains("dev-1: stopped", (await TeamAsync("stop", "dev-1")).Out, StringComparison.Ordinal);
        var up = await TeamAsync("up");
        Assert.Contains("dev-1: cannot start: wider permissions need confirmation", up.Out, StringComparison.Ordinal);
        Assert.Contains("tester: already running", up.Out, StringComparison.Ordinal);
        await Task.Delay(1500);
        Assert.False(dev.IsRunnerLocked());

        // The human accepts: the runner starts and records what it was granted; the next restart asks nothing.
        var accepted = await TeamAsync("up", "dev-1", "--accept-wider");
        Assert.Contains("dev-1: started", accepted.Out, StringComparison.Ordinal);
        await Eventually(() => dev.IsRunnerLocked() && dev.ReadState()?.State == RunnerStatus.Waiting
            && dev.ReadState()!.GrantedPermissions!.Permissions == PermissionProfile.Trusted, "dev-1 running with the granted permissions");
        Assert.Equal(["Bash(rm:*)"], dev.ReadState()!.GrantedPermissions!.Allow);
        Assert.Empty(dev.ReadState()!.GrantedPermissions!.Deny);
        var again = await TeamAsync("restart", "dev-1");
        Assert.Contains("dev-1: started", again.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("wider", again.Out, StringComparison.Ordinal);
    }

    /// <summary>T-9 fix: an agent moving its own workdir out of the granted folder (.., or a symlink inside it that points out) is asked about.</summary>
    [Theory]
    [InlineData("..")]
    [InlineData("escape")]
    public async Task An_agent_moving_its_workdir_out_of_the_granted_folder_is_not_restarted_silently(string workdir)
    {
        Assert.Equal(0, (await TeamAsync("up", "dev-1")).ExitCode);
        var dev = Files("dev-1");
        await Eventually(() => dev.ReadState()?.State == RunnerStatus.Waiting, "waiting");
        Assert.Equal(Path.GetFullPath(dir), Path.GetFullPath(dev.ReadState()!.GrantedPermissions!.Workdir!));

        // What the agent could do in its turn: a link inside its folder to the folder above, then its entry rewritten.
        File.CreateSymbolicLink(Path.Combine(dir, "escape"), Path.GetDirectoryName(dir)!);
        await File.WriteAllTextAsync(Path.Combine(dir, ".team", "agents.json"), $$"""
            {"version":1,"agents":[
              {"name":"dev-1","role":"dev","cli":"claude","permissions":"edits","workdir":"{{workdir}}"},
              {"name":"tester","role":"tester","cli":"copilot","permissions":"edits"}]}
            """);
        Assert.Contains("dev-1: stopped", (await TeamAsync("stop", "dev-1")).Out, StringComparison.Ordinal);

        var up = await TeamAsync("up", "dev-1");
        Assert.Contains("dev-1: workdir ", up.Out, StringComparison.Ordinal);
        Assert.Contains("dev-1: cannot start: wider permissions need confirmation", up.Out, StringComparison.Ordinal);
        await Task.Delay(1000);
        Assert.False(dev.IsRunnerLocked());
    }

    /// <summary>T-9: the granted workdir is recorded resolved, so retargeting the same link outside it later is wider too.</summary>
    [Fact]
    public async Task Retargeting_the_workdir_link_outside_the_granted_folder_is_not_restarted_silently()
    {
        var inside = Directory.CreateDirectory(Path.Combine(dir, "src")).FullName;
        var link = Path.Combine(dir, "work");
        File.CreateSymbolicLink(link, inside);
        await File.WriteAllTextAsync(Path.Combine(dir, ".team", "agents.json"), """
            {"version":1,"agents":[
              {"name":"dev-1","role":"dev","cli":"claude","permissions":"edits","workdir":"work"},
              {"name":"tester","role":"tester","cli":"copilot","permissions":"edits"}]}
            """);
        Assert.Equal(0, (await TeamAsync("up", "dev-1", "--accept-wider")).ExitCode); // first start with edits: confirmed
        var dev = Files("dev-1");
        await Eventually(() => dev.ReadState()?.State == RunnerStatus.Waiting, "waiting");
        Assert.Contains("dev-1: stopped", (await TeamAsync("stop", "dev-1")).Out, StringComparison.Ordinal);

        // Same agents.json; only the link now points to the folder above the project.
        File.Delete(link);
        File.CreateSymbolicLink(link, Path.GetDirectoryName(dir)!);

        var up = await TeamAsync("up", "dev-1");
        Assert.Contains("dev-1: workdir ", up.Out, StringComparison.Ordinal);
        Assert.Contains("dev-1: cannot start: wider permissions need confirmation", up.Out, StringComparison.Ordinal);
        await Task.Delay(1000);
        Assert.False(dev.IsRunnerLocked());
    }

    /// <summary>
    /// T-8 bug fix: human's answer to a permission question (perm-&lt;agent&gt;, replyTo = the agent's question) is consumed
    /// by permit, so the runner acks it without a turn; an answer to the agent's question in another thread runs a turn.
    /// </summary>
    [Fact]
    public async Task Only_humans_answers_to_permission_questions_skip_the_turn()
    {
        await TeamAsync("up", "dev-1");
        var dev = Files("dev-1");
        await Eventually(() => dev.ReadState()?.State == RunnerStatus.Waiting, "waiting");

        // What permit sends as the agent, then human's answer.
        var question = (await h.TeamAsync(dir, "--as", "dev-1", "--json", "send", "human",
            "Permission request from dev-1 (claude): Bash touch x in /work. Answer yes or no.",
            "--type", "question", "--thread", "perm-dev-1")).Json<MessageDto>();
        var answer = await TeamAsync("answer", question.Id, "yes");
        Assert.True(answer.ExitCode == 0, answer.Error);
        await Eventually(() => Log(dev).Any(e => (string?)e["event"] == "permission_answer"), "permission_answer logged");
        await Task.Delay(2000);
        Assert.Empty(Starts());
        Assert.Empty(await InboxAsync("dev-1"));

        // The agent's own question in its work thread: the answer is work, it runs a turn.
        var other = (await h.TeamAsync(dir, "--as", "dev-1", "--json", "send", "human", "Which port?",
            "--type", "question", "--thread", "login")).Json<MessageDto>();
        await TeamAsync("answer", other.Id, "5000");
        await Eventually(() => Starts().Count == 1 && dev.ReadState() is { State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "turn on the work answer");
        Assert.Contains("5000", string.Join(' ', Starts()[0].Argv), StringComparison.Ordinal);

        // An answer in perm-dev-1 from another agent (it can only see questions sent to it): not human's verdict, so it
        // reaches the agent as a normal message.
        var second = (await h.TeamAsync(dir, "--as", "dev-1", "--json", "send", "tester",
            "Permission request from dev-1 (claude): Bash touch y in /work. Answer yes or no.",
            "--type", "question", "--thread", "perm-dev-1")).Json<MessageDto>();
        var byTester = await h.TeamAsync(dir, "--as", "tester", "answer", second.Id, "yes");
        Assert.True(byTester.ExitCode == 0, byTester.Error);
        await Eventually(() => Starts().Count == 2 && dev.ReadState() is { State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "turn on another agent's answer");
        Assert.Single(Log(dev), e => (string?)e["event"] == "permission_answer");
    }

    private static List<JsonObject> Log(RunnerFiles files) =>
        File.ReadAllLines(files.LogPath).Select(l => (JsonObject)JsonNode.Parse(l)!).ToList();

    // ---- T-11: PR #14 review findings (red until fixed) --------------------------------------------------------

    /// <summary>
    /// T-11 item 1: `team run-agent` started directly (an agent can unset TEAM_AGENT, so FR-015 does not stop it) must
    /// run the wider-permissions check itself: without a terminal and without --accept-wider it refuses.
    /// </summary>
    [Fact]
    public async Task Run_agent_by_hand_refuses_permissions_widened_since_the_last_start()
    {
        Assert.Contains("dev-1: started", (await TeamAsync("up", "dev-1")).Out, StringComparison.Ordinal);
        var dev = Files("dev-1");
        await Eventually(() => dev.ReadState()?.State == RunnerStatus.Waiting, "waiting");
        Assert.Contains("dev-1: stopped", (await TeamAsync("stop", "dev-1")).Out, StringComparison.Ordinal);
        await File.WriteAllTextAsync(Path.Combine(dir, ".team", "agents.json"), """
            {"version":1,"agents":[
              {"name":"dev-1","role":"dev","cli":"claude","permissions":"trusted","acceptRisk":true,"allow":["Bash(rm:*)"]},
              {"name":"tester","role":"tester","cli":"copilot","permissions":"edits"}]}
            """);

        var (exit, output) = await RunAgentByHandAsync("dev-1", TimeSpan.FromSeconds(10));
        var started = exit is null;
        if (started)
        {
            await TeamAsync("stop", "dev-1", "--now");
        }

        Assert.False(started, "run-agent started dev-1 with the widened permissions (trusted, allow + Bash(rm:*)) without asking");
        Assert.NotEqual(0, exit);
        Assert.Contains("wider", output, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(PermissionProfile.Ask, dev.ReadState()!.GrantedPermissions!.Permissions);
    }

    /// <summary>
    /// T-11 item 3: the permission question shows the command as it is, JSON-quoted: a newline, a bidi override and
    /// double spaces stay visible (\n, \u202e, "  "), still on one line.
    /// </summary>
    [Fact]
    public async Task The_permission_question_shows_hidden_characters_of_the_command()
    {
        var request = new JsonObject
        {
            ["hookName"] = "permissionRequest",
            ["sessionId"] = "s",
            ["timestamp"] = 1,
            ["cwd"] = dir,
            ["toolName"] = "bash",
            ["toolInput"] = new JsonObject { ["command"] = "touch a\nrm  -rf b\u202ec" },
            ["permissionSuggestions"] = new JsonArray(),
        }.ToJsonString();
        Script("tester", "copilot",
            new JsonObject { ["fake"] = "exec", ["argv"] = new JsonArray("${TEAM_EXE}", "permit", "--copilot-hook"), ["stdin"] = request }.ToJsonString(),
            Ack);
        await TeamAsync("up", "tester");
        var tester = Files("tester");
        await Eventually(() => tester.ReadState()?.State == RunnerStatus.Waiting, "waiting");
        await HumanSendsAsync("tester", "run it");

        MessageDto? question = null;
        await EventuallyAsync(async () => (question = (await InboxAsync("human")).FirstOrDefault(m => m.Type == MessageType.Question)) is not null,
            "permission question", 30);
        await TeamAsync("answer", question!.Id, "no");

        Assert.Equal(2, question.Body.Split('\n').Length); // our words, then the request on one line (010)
        Assert.Contains("\\n", question.Body, StringComparison.Ordinal);       // the newline, visible
        Assert.Contains("\\u202e", question.Body, StringComparison.OrdinalIgnoreCase); // the bidi override, visible
        Assert.Contains("rm  -rf", question.Body, StringComparison.Ordinal);    // whitespace preserved
    }

    /// <summary>
    /// 010 (T023): with delegation on, the actions of a turn go to the lead, who approves one (it runs after the undo
    /// window), denies one and passes one to the human; a push goes straight to the human.
    /// </summary>
    [Fact]
    public async Task With_delegation_on_the_lead_answers_the_requests_of_a_turn_and_a_push_reaches_the_human()
    {
        await File.WriteAllTextAsync(Path.Combine(dir, ".team", "agents.json"), """
            {"version":1,"defaults":{"delegation":{"lead":true,"undoSeconds":10}},"agents":[
              {"name":"tester","role":"tester","cli":"copilot"}]}
            """);
        var invite = await h.TeamAsync(dir, "invite", "tl", "--role", "lead");
        Assert.True(invite.ExitCode == 0, invite.Error);
        Assert.Equal(0, await CliApp.RunAsync(["join", "tl", "--role", "lead", "--cli", "copilot", "--invite-stdin"], h.Env(dir) with { In = new StringReader(invite.Out) }));
        string Ask(string command) => new JsonObject
        {
            ["fake"] = "exec",
            ["argv"] = new JsonArray("${TEAM_EXE}", "permit", "--copilot-hook"),
            ["stdin"] = new JsonObject
            {
                ["hookName"] = "permissionRequest", ["cwd"] = dir, ["toolName"] = "bash", ["toolInput"] = new JsonObject { ["command"] = command },
            }.ToJsonString(),
        }.ToJsonString();
        Script("tester", "copilot", Ask("make one"), Ask("make two"), Ask("make three"), Ask("git push origin main"), Ack);

        Assert.Contains("wider permissions", (await TeamAsync("up", "tester")).Out, StringComparison.Ordinal); // the human must confirm delegation
        var up = await TeamAsync("up", "tester", "--accept-wider");
        Assert.Contains("tester: started", up.Out, StringComparison.Ordinal);
        await Eventually(() => Files("tester").ReadState()?.State == RunnerStatus.Waiting, "waiting");
        await HumanSendsAsync("tester", "build and push");

        async Task<PermissionDto> RequestAsync(string command, PermissionState state)
        {
            PermissionDto? found = null;
            await EventuallyAsync(async () =>
            {
                await h.TeamAsync(dir, "--as", "tl", "busy"); // the lead is there, at work
                found = (await TeamAsync("--json", "permission", "list", "--all")).Json<List<PermissionDto>>()
                    .FirstOrDefault(p => p.Request.Contains($"\"{command}\"", StringComparison.Ordinal) && p.State == state);
                return found is not null;
            }, $"'{command}' in {state}", 30);
            return found!;
        }
        async Task LeadAsync(string verdict, string id, string reason)
        {
            var res = await h.TeamAsync(dir, "--as", "tl", "permission", verdict, id, "--reason", reason);
            Assert.True(res.ExitCode == 0, res.Error);
        }

        await LeadAsync("approve", (await RequestAsync("make one", PermissionState.Lead)).Id, "part of the task");
        await EventuallyAsync(async () => (await TeamAsync("runners")).Out.Contains("permission (undo)", StringComparison.Ordinal), "undo window in team runners", 8);
        await RequestAsync("make one", PermissionState.Allowed);
        await LeadAsync("deny", (await RequestAsync("make two", PermissionState.Lead)).Id, "not needed");
        await LeadAsync("escalate", (await RequestAsync("make three", PermissionState.Lead)).Id, "not sure");
        var third = await RequestAsync("make three", PermissionState.Human);
        Assert.Equal(0, (await TeamAsync("answer", third.QuestionId!, "yes")).ExitCode);
        var push = await RequestAsync("git push origin main", PermissionState.Human);
        Assert.Equal("push", push.Category);
        Assert.Equal(0, (await TeamAsync("permission", "deny", push.Id)).ExitCode);

        await Eventually(() => Files("tester").ReadState() is { State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "turn done");
        var verdicts = fake.ReadLog().Where(r => r.Event == "exec" && r.ExecArgv is { } a && a.Contains("--copilot-hook"))
            .Select(r => (string?)JsonNode.Parse(r.Stdout!)!["behavior"]);
        Assert.Equal(["allow", "deny", "allow", "deny"], verdicts);
    }

    /// <summary>
    /// HOTFIX-005 (T-13): inside a turn `team --as human answer <question> yes` (permit bypass with human's token) and
    /// `team --as <other agent>` are refused; the question stays unanswered.
    /// </summary>
    [Fact]
    public async Task Inside_a_turn_acting_as_human_or_another_agent_is_refused()
    {
        await TeamAsync("up", "dev-1");
        var dev = Files("dev-1");
        await Eventually(() => dev.ReadState()?.State == RunnerStatus.Waiting, "waiting");
        var question = (await h.TeamAsync(dir, "--as", "dev-1", "--json", "send", "human", "May I deploy?", "--type", "question", "--thread", "deploy"))
            .Json<MessageDto>();
        Script("dev-1", "claude",
            Exec("--as", "human", "answer", question.Id, "yes"),
            Exec("--as", "tester", "inbox"),
            Exec("--as", "dev-1", "inbox"),
            Ack);
        await HumanSendsAsync("dev-1", "go");

        await Eventually(() => fake.ReadLog().Count(r => r.Event == "exec") == 4 && dev.ReadState() is { State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "turn done");

        var execs = fake.ReadLog().Where(r => r.Event == "exec").ToList();
        Assert.All(execs.Take(2), r =>
        {
            Assert.NotEqual(0, r.ExitCode);
            Assert.Contains("refused inside an agent session: you are dev-1", r.Stderr, StringComparison.Ordinal);
        });
        Assert.True(execs[2].ExitCode == 0, execs[2].Stderr);
        var thread = (await TeamAsync("--json", "thread", "deploy")).Json<List<MessageDto>>();
        Assert.DoesNotContain(thread, m => m.Type == MessageType.Answer);
    }

    /// <summary>
    /// T-11 item 4: a CLI whose runner was killed keeps running in its own process group; the next runner start kills
    /// it before the recovery turn and logs 'orphan_cli_killed'.
    /// </summary>
    [Fact]
    public async Task The_next_runner_kills_the_cli_left_running_by_a_killed_runner()
    {
        await TeamAsync("up", "dev-1");
        var dev = Files("dev-1");
        await Eventually(() => dev.ReadState()?.State == RunnerStatus.Waiting, "waiting");
        await HumanSendsAsync("dev-1", "first");
        await Eventually(() => dev.ReadState() is { State: RunnerStatus.Waiting, SessionCreated: true }, "session created");

        Script("dev-1", "claude", Sleep(120_000));
        await HumanSendsAsync("dev-1", "long job");
        await Eventually(() => dev.ReadState()?.State == RunnerStatus.Running && Starts().Count == 2, "long turn running");
        var orphan = Starts()[1].Pid;
        using (var runner = Process.GetProcessById(dev.ReadState()!.Pid))
        {
            runner.Kill(entireProcessTree: false); // the runner only, as a crash or kill -9 would
        }

        await Eventually(() => !dev.IsRunnerLocked(), "runner gone");
        Assert.True(IsAlive(orphan), "the CLI should have outlived its runner for this test");

        Script("dev-1", "claude", Ack);
        Assert.Contains("dev-1: started", (await TeamAsync("up", "dev-1")).Out, StringComparison.Ordinal);
        try
        {
            await Eventually(() => !IsAlive(orphan), "orphan CLI killed by the new runner", 20);
            // The runner logs the event right after the kill: wait for it rather than read the log at once.
            await Eventually(() => Log(dev).Any(e => (string?)e["event"] == "orphan_cli_killed"), "orphan_cli_killed logged");
        }
        finally
        {
            Kill(orphan);
        }
    }

    /// <summary>
    /// T-11 item 7: links are resolved component by component before '..' is applied: 'out/..' where out points
    /// outside the project is outside (GetFullPath would fold it back into the project root), so it is wider; with
    /// --accept-wider the CLI really runs there.
    /// </summary>
    [Fact]
    public async Task A_workdir_going_up_through_a_symlink_is_resolved_before_the_dot_dot()
    {
        Assert.Equal(0, (await TeamAsync("up", "dev-1")).ExitCode);
        var dev = Files("dev-1");
        await Eventually(() => dev.ReadState()?.State == RunnerStatus.Waiting, "waiting");
        Assert.Contains("dev-1: stopped", (await TeamAsync("stop", "dev-1")).Out, StringComparison.Ordinal);

        var outside = Directory.CreateDirectory(Path.Combine(h.Root, "other", "sub")).FullName;
        File.CreateSymbolicLink(Path.Combine(dir, "out"), outside);
        await File.WriteAllTextAsync(Path.Combine(dir, ".team", "agents.json"), """
            {"version":1,"agents":[
              {"name":"dev-1","role":"dev","cli":"claude","permissions":"edits","workdir":"out/.."},
              {"name":"tester","role":"tester","cli":"copilot","permissions":"edits"}]}
            """);

        var up = await TeamAsync("up", "dev-1");
        Assert.Contains("dev-1: cannot start: wider permissions need confirmation", up.Out, StringComparison.Ordinal);
        await Task.Delay(1000);
        Assert.False(dev.IsRunnerLocked());

        // Accepted: the CLI runs where the path really leads, the folder above the link's target.
        Script("dev-1", "claude", Ack);
        Assert.Contains("dev-1: started", (await TeamAsync("up", "dev-1", "--accept-wider")).Out, StringComparison.Ordinal);
        await Eventually(() => dev.IsRunnerLocked() && dev.ReadState()?.State == RunnerStatus.Waiting, "waiting again");
        await HumanSendsAsync("dev-1", "where are you");
        await Eventually(() => Starts().Count == 1 && dev.ReadState() is { State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "turn done");
        Assert.Equal(Path.GetFullPath(Path.Combine(h.Root, "other")), Path.GetFullPath(Starts()[^1].Cwd));
    }

    /// <summary>
    /// T-11 item 12: a confirmed cli change (claude -> copilot) starts a new session: the old Claude session id is not
    /// resumed by Copilot; 'session_reset' is logged.
    /// </summary>
    [Fact]
    public async Task A_confirmed_cli_change_starts_a_new_session()
    {
        await TeamAsync("up", "dev-1");
        var dev = Files("dev-1");
        await Eventually(() => dev.ReadState()?.State == RunnerStatus.Waiting, "waiting");
        await HumanSendsAsync("dev-1", "first");
        await Eventually(() => dev.ReadState() is { State: RunnerStatus.Waiting, SessionCreated: true }, "claude session created");
        var claudeSession = dev.ReadState()!.SessionId;
        Assert.Contains("dev-1: stopped", (await TeamAsync("stop", "dev-1")).Out, StringComparison.Ordinal);

        await File.WriteAllTextAsync(Path.Combine(dir, ".team", "agents.json"), """
            {"version":1,"agents":[
              {"name":"dev-1","role":"dev","cli":"copilot","permissions":"edits"},
              {"name":"tester","role":"tester","cli":"copilot","permissions":"edits"}]}
            """);
        Script("dev-1", "copilot", Ack);
        var up = await TeamAsync("up", "dev-1", "--accept-wider");
        Assert.Contains("dev-1: cli claude -> copilot", up.Out, StringComparison.Ordinal);
        Assert.Contains("dev-1: started", up.Out, StringComparison.Ordinal);
        await Eventually(() => dev.IsRunnerLocked() && dev.ReadState()?.State == RunnerStatus.Waiting, "copilot runner waiting");

        await HumanSendsAsync("dev-1", "second");
        await Eventually(() => Starts().Count == 2 && dev.ReadState() is { State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "copilot turn");
        var copilotTurn = Starts()[1];
        Assert.Equal("copilot", copilotTurn.Cli);
        Assert.DoesNotContain(copilotTurn.Argv, a => a.Contains(claudeSession, StringComparison.OrdinalIgnoreCase));
        Assert.NotEqual(claudeSession, dev.ReadState()!.SessionId);
        Assert.Contains(Log(dev), e => (string?)e["event"] == "session_reset");
    }

    /// <summary>
    /// T-11 item 14: the recovery turn gets every unacknowledged message, not only the first page of the inbox (later
    /// ones would never start a turn: wait only wakes on new messages).
    /// </summary>
    [Fact]
    public async Task The_recovery_turn_gets_every_unacknowledged_message_beyond_one_page()
    {
        await TeamAsync("up", "dev-1");
        var dev = Files("dev-1");
        await Eventually(() => dev.ReadState()?.State == RunnerStatus.Waiting, "waiting");
        await HumanSendsAsync("dev-1", "first");
        await Eventually(() => dev.ReadState() is { State: RunnerStatus.Waiting, SessionCreated: true }, "session created");

        Script("dev-1", "claude", Sleep(120_000));
        await HumanSendsAsync("dev-1", "msg-000");
        await Eventually(() => dev.ReadState()?.State == RunnerStatus.Running && Starts().Count == 2, "turn running");
        Kill(dev.ReadState()!.Pid);
        Kill(Starts()[1].Pid);
        await Eventually(() => !dev.IsRunnerLocked(), "runner gone");

        // 120 more while the runner is down: 121 unacknowledged in all.
        for (var i = 1; i <= 120; i++)
        {
            var res = await h.TeamAsync(dir, "--as", "human", "send", "dev-1", $"msg-{i:000}");
            Assert.Equal(0, res.ExitCode);
        }

        Script("dev-1", "claude", Ack);
        Assert.Contains("dev-1: started", (await TeamAsync("up", "dev-1")).Out, StringComparison.Ordinal);
        await Eventually(() => Starts().Count >= 3 && dev.ReadState() is { State: RunnerStatus.Waiting, TurnInProgress: false }, "recovery turn done", 30);

        var recovery = string.Join(' ', Starts()[2].Argv);
        Assert.Contains(Prompts.RecoveryLine, recovery, StringComparison.Ordinal);
        var missing = Enumerable.Range(0, 121).Select(i => $"msg-{i:000}").Where(m => !recovery.Contains(m, StringComparison.Ordinal)).ToList();
        Assert.True(missing.Count == 0, $"{missing.Count} unacknowledged messages not in the recovery turn: {string.Join(", ", missing.Take(10))}");
        Assert.Empty(await InboxAsync("dev-1"));
    }

    /// <summary>T-11 item 8: `team run-agent` by hand installs the Copilot hook for a Copilot agent that asks, like `team up`.</summary>
    [Fact]
    public async Task Run_agent_by_hand_installs_the_copilot_hook()
    {
        var hook = Path.Combine(h.Home, ".copilot", "hooks", "agent-team.json");
        Assert.False(File.Exists(hook));

        var (exit, output) = await RunAgentByHandAsync("tester", TimeSpan.FromSeconds(5));
        try
        {
            Assert.True(exit is null, $"run-agent ended: {exit} {output}");
            await Eventually(() => File.Exists(hook), "hook installed");
            Assert.Contains("permit --copilot-hook", await File.ReadAllTextAsync(hook), StringComparison.Ordinal);
        }
        finally
        {
            await TeamAsync("stop", "tester", "--now");
        }
    }

    /// <summary>T-11 item 9: a CLI older than the adapter's minimum is not started, by up ('cannot start') or by run-agent.</summary>
    [Fact]
    public async Task A_cli_older_than_the_minimum_is_not_started()
    {
        shellVariables["FAKE_CLI_VERSION"] = "2.0.9";

        var up = await TeamAsync("up", "dev-1");
        Assert.Contains("dev-1: cannot start:", up.Out, StringComparison.Ordinal);
        Assert.Contains("2.0.9", up.Out, StringComparison.Ordinal);
        Assert.Contains("2.1.0", up.Out, StringComparison.Ordinal);
        var (exit, output) = await RunAgentByHandAsync("dev-1", TimeSpan.FromSeconds(10));
        if (exit is null)
        {
            await TeamAsync("stop", "dev-1", "--now");
        }

        Assert.NotNull(exit);
        Assert.NotEqual(0, exit);
        Assert.Contains("2.0.9", output, StringComparison.Ordinal);
        Assert.False(Files("dev-1").IsRunnerLocked());
        Assert.Empty(Starts());
    }

    /// <summary>T-11 item 10: `team stop --all` stops the runners even when .team/agents.json no longer parses.</summary>
    [Fact]
    public async Task Stop_all_works_when_agents_json_is_invalid()
    {
        Assert.Equal(0, (await TeamAsync("up")).ExitCode);
        await EventuallyAsync(async () => (await RunnersAsync()).All(r => r.State == "waiting"), "both waiting");
        await File.WriteAllTextAsync(Path.Combine(dir, ".team", "agents.json"), "{ this is not json");

        var stop = await TeamAsync("stop", "--all");
        Assert.True(stop.ExitCode == 0, stop.Error + stop.Out);
        Assert.Contains("dev-1: stopped", stop.Out, StringComparison.Ordinal);
        Assert.Contains("tester: stopped", stop.Out, StringComparison.Ordinal);
        Assert.False(Files("dev-1").IsRunnerLocked());
        Assert.False(Files("tester").IsRunnerLocked());
    }

    // ---- T-12: PR #14 second review (red until fixed) -----------------------------------------------------------

    /// <summary>
    /// T-12 item 6: a batch's prompt is bounded (96 KiB): three 60 KB messages that arrived together do not make one
    /// 180 KB argument (over Linux's 128 KiB per argument, the CLI would not even start); the rest waits for the next turn.
    /// </summary>
    [Fact]
    public async Task A_batch_larger_than_the_prompt_bound_is_split_over_turns()
    {
        Script("dev-1", "claude"); // no ack: messages left out of a prompt must stay pending
        Assert.Equal(0, (await TeamAsync("up", "dev-1")).ExitCode);
        var dev = Files("dev-1");
        await Eventually(() => dev.ReadState()?.State == RunnerStatus.Waiting, "waiting");
        Assert.Contains("dev-1: stopped", (await TeamAsync("stop", "dev-1")).Out, StringComparison.Ordinal);

        for (var i = 1; i <= 3; i++)
        {
            await HumanSendsAsync("dev-1", $"BIG-{i} " + new string('x', 60_000));
        }

        Assert.Contains("dev-1: started", (await TeamAsync("up", "dev-1")).Out, StringComparison.Ordinal);
        await Eventually(() => Enumerable.Range(1, 3).All(i => Starts().Any(t => string.Join(' ', t.Argv).Contains($"BIG-{i} ", StringComparison.Ordinal)))
            && dev.ReadState() is { State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "every big message handed to a turn", 30);

        Assert.All(Starts(), t =>
        {
            var prompt = t.Argv[t.Argv.ToList().IndexOf("-p") + 1];
            Assert.True(System.Text.Encoding.UTF8.GetByteCount(prompt) <= 96 * 1024, $"prompt of {System.Text.Encoding.UTF8.GetByteCount(prompt)} bytes");
        });
        Assert.True(Starts().Count >= 2);
        Assert.Equal(0, dev.ReadState()!.ConsecutiveFailures);
    }

    /// <summary>
    /// T-12 item 5: the recovery batch is persisted like a normal delivery: a runner killed again during its recovery
    /// turn recovers the same messages once more on the next start.
    /// </summary>
    [Fact]
    public async Task A_runner_killed_during_its_recovery_turn_recovers_the_messages_again()
    {
        await TeamAsync("up", "dev-1");
        var dev = Files("dev-1");
        await Eventually(() => dev.ReadState()?.State == RunnerStatus.Waiting, "waiting");
        await HumanSendsAsync("dev-1", "first");
        await Eventually(() => dev.ReadState() is { State: RunnerStatus.Waiting, SessionCreated: true }, "session created");

        Script("dev-1", "claude", Sleep(120_000));
        await HumanSendsAsync("dev-1", "survives two crashes");
        await Eventually(() => dev.ReadState()?.State == RunnerStatus.Running && Starts().Count == 2, "turn running");
        Kill(dev.ReadState()!.Pid);
        Kill(Starts()[1].Pid);
        await Eventually(() => !dev.IsRunnerLocked(), "runner gone");

        // Recovery turn, killed again.
        Assert.Contains("dev-1: started", (await TeamAsync("up", "dev-1")).Out, StringComparison.Ordinal);
        await Eventually(() => dev.ReadState()?.State == RunnerStatus.Running && Starts().Count == 3, "recovery turn running");
        Assert.Contains(Prompts.RecoveryLine, string.Join(' ', Starts()[2].Argv), StringComparison.Ordinal);
        Kill(dev.ReadState()!.Pid);
        Kill(Starts()[2].Pid);
        await Eventually(() => !dev.IsRunnerLocked(), "runner gone again");

        Script("dev-1", "claude", Ack);
        Assert.Contains("dev-1: started", (await TeamAsync("up", "dev-1")).Out, StringComparison.Ordinal);
        await Eventually(() => Starts().Count >= 4 && dev.ReadState() is { State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "second recovery", 30);
        var second = string.Join(' ', Starts()[3].Argv);
        Assert.Contains(Prompts.RecoveryLine, second, StringComparison.Ordinal);
        Assert.Contains("survives two crashes", second, StringComparison.Ordinal);
        Assert.Empty(await InboxAsync("dev-1"));
    }

    // ---- helpers -----------------------------------------------------------------------------------------------

    private static string TeamExecutable => Path.Combine(AppContext.BaseDirectory, "team");

    /// <summary>A human command, in-process, with the environment the human's shell would give (FakeCli on PATH).</summary>
    private Task<Run> TeamAsync(params string[] args) => TeamTypingAsync(null, args);

    /// <param name="input">What the human types (stdin is then a terminal); null: stdin is not a terminal.</param>
    private async Task<Run> TeamTypingAsync(string? input, params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var childEnvironment = ChildEnvironment();
        var env = h.Env(dir) with
        {
            Out = output,
            Error = error,
            Variables = new Dictionary<string, string?>(shellVariables.Select(kv => KeyValuePair.Create(kv.Key, (string?)kv.Value))) { [CliEnvironment.HomeVariable] = dataDir, ["PATH"] = fake.PathVariable },
            TeamExecutable = TeamExecutable,
            Processes = new EnvironmentHost(new ProcessHost(), childEnvironment),
            In = new StringReader(input ?? ""),
            InputIsTerminal = input is not null,
        };
        var exit = await Task.Run(() => CliApp.RunAsync(["--as", "human", .. args], env));
        return new Run(exit, output.ToString(), error.ToString());
    }

    /// <summary>What the human's shell gives the processes `team up` starts (FakeCli on PATH, the test's data folder).</summary>
    /// <summary>Extra variables of the human's shell for a test (in-process commands and the processes they start).</summary>
    private readonly Dictionary<string, string> shellVariables = [];

    private Dictionary<string, string> ChildEnvironment()
    {
        var env = BaseChildEnvironment();
        foreach (var (key, value) in shellVariables)
        {
            env[key] = value;
        }

        return env;
    }

    private Dictionary<string, string> BaseChildEnvironment() => new(fake.Environment)
    {
        [CliEnvironment.HomeVariable] = dataDir,
        ["HOME"] = h.Home,
        ["FAKE_CLI_SCRIPT"] = scripts,
        ["TEAM_EXE"] = TeamExecutable,
        // The test may itself run inside an agent session: the runners are the human's.
        [CliEnvironment.AgentVariable] = "",
        [RunnerEnvironment.Runner] = "",
    };

    /// <summary>`team run-agent` started by hand as a real process (stdin not a terminal); null exit = still running after <paramref name="wait"/>.</summary>
    private async Task<(int? Exit, string Output)> RunAgentByHandAsync(string agent, TimeSpan wait)
    {
        var info = new ProcessStartInfo(TeamExecutable)
        {
            WorkingDirectory = dir,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in (string[])["run-agent", agent])
        {
            info.ArgumentList.Add(arg);
        }

        foreach (var (key, value) in ChildEnvironment())
        {
            info.Environment[key] = value;
        }

        info.Environment[CliEnvironment.ProjectVariable] = projectId;
        info.Environment[CliEnvironment.ServerVariable] = h.ServerUrl;
        using var process = Process.Start(info)!;
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(wait))
        {
            return (null, "");
        }

        return (process.ExitCode, await stdout + await stderr);
    }

    private static bool IsAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private RunnerFiles Files(string agent) => RunnerFiles.For(dataDir, projectId, agent);

    private async Task<List<(string Agent, string State)>> RunnersAsync()
    {
        var res = await TeamAsync("--json", "runners");
        return JsonNode.Parse(res.Out)!.AsArray().Select(r => ((string)r!["agent"]!, (string)r["state"]!)).ToList();
    }

    private void Script(string agent, string cli, params string[] directives)
    {
        var recorded = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Recorded", $"{cli}-first-turn.jsonl"))
            .Where(l => l.Trim().Length > 0).ToList();
        File.WriteAllLines(Path.Combine(scripts, agent + ".jsonl"), [recorded[0], .. directives, .. recorded.Skip(1)]);
    }

    private static string Ack => Exec("--as", "${TEAM_AGENT}", "ack", "--all");

    private static string Exec(params string[] teamArgs) =>
        new JsonObject { ["fake"] = "exec", ["argv"] = new JsonArray([(JsonNode)"${TEAM_EXE}", .. teamArgs.Select(a => (JsonNode)a)]) }.ToJsonString();

    /// <summary>`env <envArgs> team <teamArgs>` from the turn: the agent rewriting its own variables.</summary>
    private static string EnvExec(string[] envArgs, params string[] teamArgs) =>
        new JsonObject { ["fake"] = "exec", ["argv"] = new JsonArray([(JsonNode)"/usr/bin/env", .. envArgs.Select(a => (JsonNode)a), "${TEAM_EXE}", .. teamArgs.Select(a => (JsonNode)a)]) }.ToJsonString();

    private static string Sleep(int ms) => new JsonObject { ["fake"] = "sleep", ["ms"] = ms }.ToJsonString();

    /// <summary>The turns (`-p`); run-agent also starts the CLI for `--version`.</summary>
    private List<FakeCliRecord> Starts() => fake.ReadLog().Where(r => r.Event == "start" && (r.Argv.Contains("-p") || r.Argv.FirstOrDefault() == "exec")).ToList();

    private async Task HumanSendsAsync(string to, string body)
    {
        var res = await TeamAsync("send", to, body);
        Assert.True(res.ExitCode == 0, res.Error);
    }

    private async Task<List<MessageDto>> InboxAsync(string agent) =>
        (await h.TeamAsync(dir, "--as", agent, "--json", "inbox")).Json<List<MessageDto>>();

    private async Task<AgentStatus> StatusAsync(string agent) =>
        (await h.TeamAsync(dir, "--json", "members")).Json<List<AgentDto>>().Single(a => a.Name == agent).Status;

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

    private Task Eventually(Func<bool> condition, string what, int seconds = 15) =>
        EventuallyAsync(() => Task.FromResult(condition()), what, seconds);

    private async Task EventuallyAsync(Func<Task<bool>> condition, string what, int seconds = 15)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting for: {what}\n{Diagnostics()}");
            await Task.Delay(50);
        }
    }

    /// <summary>What the runners and the FakeCli did, for a timeout message.</summary>
    private string Diagnostics()
    {
        var text = new System.Text.StringBuilder();
        foreach (var files in RunnerFiles.ForProject(dataDir, projectId))
        {
            text.AppendLine($"--- {files.Agent}: locked={files.IsRunnerLocked()} state={(File.Exists(files.StatePath) ? File.ReadAllText(files.StatePath) : "-")}");
            if (File.Exists(files.LogPath))
            {
                foreach (var line in File.ReadLines(files.LogPath).TakeLast(30))
                {
                    text.AppendLine(line.Length > 400 ? line[..400] : line);
                }
            }
        }

        text.AppendLine("--- fake cli");
        foreach (var r in fake.ReadLog())
        {
            text.AppendLine($"{r.Event} {r.Cli} pid={r.Pid} exit={r.ExitCode} {string.Join(' ', r.ExecArgv ?? r.Argv.Take(4))} {r.Stderr}");
        }

        return text.ToString();
    }
}
