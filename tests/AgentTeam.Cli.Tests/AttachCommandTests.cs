using System.Text.Json.Nodes;
using AgentTeam.Cli.Commands;
using AgentTeam.Cli.Config;
using AgentTeam.Contracts;
using AgentTeam.FakeCli;
using AgentTeam.Cli.Runner;

namespace AgentTeam.Cli.Tests;

/// <summary>`team attach &lt;name&gt; [--now]` (specs/005 FR-017): the session lock around an interactive CLI, with a fake process host.</summary>
public sealed class AttachCommandTests : IDisposable
{
    readonly TempDirs dirs = new();
    readonly RunnerFiles files;
    static readonly CliInvocation Invocation = new("/usr/bin/claude", ["--resume", "s1"], "/work/shop", new Dictionary<string, string> { ["TEAM_AGENT"] = "be-dev" });

    public AttachCommandTests()
    {
        files = RunnerFiles.For(dirs.DataDir, "01PROJECT", "be-dev");
        files.EnsureDirectory();
    }

    public void Dispose() => dirs.Dispose();

    /// <summary>Records the interactive run; can block until released, return an exit code or throw.</summary>
    sealed class FakeHost : IProcessHost, IProcessGroupHost
    {
        public HashSet<CliProcess> Alive { get; } = [];
        public List<CliProcess> Killed { get; } = [];

        public Task<ProcessResult> RunAsync(CliInvocation invocation, Action<CliProcess> onStarted, Action<string> onStdout,
            Action<string> onStderr, CancellationToken ct) => throw new NotSupportedException();

        public bool IsAlive(CliProcess process) => Alive.Contains(process);

        public Task<int> EndGroupAsync(CliProcess process, CancellationToken ct) => Task.FromResult(0);

        public Task KillAsync(CliProcess process, CancellationToken ct)
        {
            Killed.Add(process);
            Alive.Remove(process);
            return Task.CompletedTask;
        }

        public List<CliInvocation> Interactive { get; } = [];
        public Func<RunnerFiles, int> OnRun { get; init; } = _ => 0;
        public required RunnerFiles Files { get; init; }
        public bool SessionLockedDuringRun { get; private set; }

        public Task<ProcessResult> RunAsync(CliInvocation invocation, Action<string> onStdout, Action<string> onStderr, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<int> RunInteractiveAsync(CliInvocation invocation, CancellationToken ct)
        {
            Interactive.Add(invocation);
            SessionLockedDuringRun = Files.IsSessionLocked();
            return Task.FromResult(OnRun(Files));
        }

        public int StartDetached(CliInvocation invocation) => throw new NotSupportedException();
    }

    AttachSession Session(FakeHost host, List<string> said, List<string>? interrupts = null) => new(
        files, host, () => Invocation, () => interrupts?.Add("interrupt"), said.Add, TimeProvider.System, TimeSpan.FromMilliseconds(10));

    List<string> Events() => File.Exists(files.LogPath)
        ? File.ReadAllLines(files.LogPath).Select(l => (string)JsonNode.Parse(l)!["event"]!).ToList()
        : [];

    void StateWithCli(CliProcess cli) => files.WriteState(new RunnerState
    {
        Agent = "be-dev", ProjectId = "01PROJECT", Cli = "claude", Pid = 1, State = RunnerStatus.Running,
        Since = DateTimeOffset.UtcNow, SessionId = "s1", SessionCreated = true, CliProcess = cli,
    });

    [Fact]
    public async Task A_CLI_left_running_by_a_dead_runner_is_stopped_before_attaching()
    {
        // PR #14 item 4: the dead runner released session.lock, but its CLI still works on the session.
        var orphan = new CliProcess(777, DateTimeOffset.UtcNow);
        StateWithCli(orphan);
        var host = new FakeHost { Files = files };
        host.Alive.Add(orphan);

        await Session(host, []).RunAsync(now: false, CancellationToken.None);

        Assert.Equal([orphan], host.Killed);
        Assert.Single(host.Interactive);
        Assert.Equal(["orphan_cli_killed", "attached", "detached"], Events());
    }

    [Fact]
    public async Task The_CLI_of_a_live_runner_is_not_an_orphan()
    {
        var cli = new CliProcess(777, DateTimeOffset.UtcNow);
        StateWithCli(cli);
        var host = new FakeHost { Files = files };
        host.Alive.Add(cli);
        using var runnerLock = files.TryLockRunner();

        await Session(host, []).RunAsync(now: false, CancellationToken.None);

        Assert.Empty(host.Killed);
    }

    [Fact]
    public async Task Free_session_runs_the_cli_interactively_holding_the_lock_and_returns_its_exit_code()
    {
        var host = new FakeHost { Files = files, OnRun = _ => 7 };
        var said = new List<string>();

        var exit = await Session(host, said).RunAsync(now: false, CancellationToken.None);

        Assert.Equal(7, exit);
        Assert.NotNull(files.LastDetach());
        Assert.Same(Invocation, Assert.Single(host.Interactive));
        Assert.True(host.SessionLockedDuringRun);
        Assert.False(files.IsSessionLocked());
        var warning = Assert.Single(said);
        Assert.Contains("be-dev", warning);
        Assert.Contains("directives", warning);
        Assert.Contains("exit", warning);
        Assert.Equal(["attached", "detached"], Events());
    }

    [Fact]
    public async Task Failed_detach_timestamp_preserves_the_exit_code_and_detached_event()
    {
        Directory.CreateDirectory(Path.Combine(files.Directory, "detach.json"));
        var host = new FakeHost { Files = files, OnRun = _ => 7 };

        var exit = await Session(host, []).RunAsync(now: false, TestContext.Current.CancellationToken);

        Assert.Equal(7, exit);
        Assert.Equal(["attached", "detach_record_failed", "detached"], Events());
    }

    [Fact]
    public async Task An_unwritable_log_during_detach_preserves_the_exit_code()
    {
        var host = new FakeHost
        {
            Files = files,
            OnRun = f =>
            {
                Directory.CreateDirectory(Path.Combine(f.Directory, "detach.json"));
                File.Delete(f.LogPath);
                Directory.CreateDirectory(f.LogPath);
                return 7;
            },
        };

        Assert.Equal(7, await Session(host, []).RunAsync(now: false, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_turn_in_progress_is_waited_for_and_said()
    {
        var host = new FakeHost { Files = files };
        var said = new List<string>();
        var turn = files.TryLockSession()!;

        var attach = Session(host, said).RunAsync(now: false, CancellationToken.None);
        await Task.Delay(100);
        Assert.False(attach.IsCompleted);
        Assert.Equal(["waiting for the current turn…"], said);
        Assert.Empty(host.Interactive);

        turn.Dispose();
        Assert.Equal(0, await attach.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Single(host.Interactive);
        Assert.Equal(["attach_wait", "attached", "detached"], Events());
    }

    [Fact]
    public async Task Now_requests_an_interrupt_of_the_current_turn()
    {
        var host = new FakeHost { Files = files };
        var said = new List<string>();
        var interrupts = new List<string>();
        var turn = files.TryLockSession()!;

        var attach = Session(host, said, interrupts).RunAsync(now: true, CancellationToken.None);
        await Task.Delay(100);
        Assert.Equal(["interrupt"], interrupts);
        Assert.Equal(["interrupting the current turn…"], said);

        turn.Dispose();
        Assert.Equal(0, await attach.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task Now_with_a_free_session_interrupts_nothing()
    {
        var interrupts = new List<string>();

        await Session(new FakeHost { Files = files }, [], interrupts).RunAsync(now: true, CancellationToken.None);

        Assert.Empty(interrupts);
    }

    [Fact]
    public async Task The_lock_is_released_when_the_cli_fails_to_start()
    {
        var host = new FakeHost { Files = files, OnRun = _ => throw new InvalidOperationException("cannot start claude") };

        await Assert.ThrowsAsync<InvalidOperationException>(() => Session(host, []).RunAsync(now: false, CancellationToken.None));

        Assert.False(files.IsSessionLocked());
        Assert.Equal(["attached", "detached"], Events());
    }

    [Fact]
    public async Task Canceling_while_waiting_never_runs_the_cli()
    {
        var host = new FakeHost { Files = files };
        using var turn = files.TryLockSession()!;
        using var cts = new CancellationTokenSource();

        var attach = Session(host, []).RunAsync(now: false, cts.Token);
        await Task.Delay(50);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => attach);
        Assert.Empty(host.Interactive);
    }

    // ---- the command: team attach <name> [--now] ----------------------------------------------------------------

    const string Session1 = "5f0c2f4e-0000-4000-8000-000000000001";

    /// <summary>A project whose runner for be-dev wrote agent.json and state.json; PATH holds only the fake claude.</summary>
    CliEnvironment CommandEnv(FakeCliPath fake, FakeHost host, bool sessionCreated = true, bool runner = true, string cli = "claude")
    {
        new ProjectConfig { ProjectId = "01PROJECT", Name = "shop", Server = "http://127.0.0.1:5199" }.Save(dirs.Project);
        if (runner)
        {
            files.WriteAgent(new RunnerAgent("01PROJECT", "http://127.0.0.1:5199",
                new AgentSpec { Name = "be-dev", Role = "dev", Cli = cli, Workdir = dirs.Project, Model = "opus", Permissions = PermissionProfile.Edits }));
            files.WriteState(new RunnerState
            {
                Agent = "be-dev", ProjectId = "01PROJECT", Cli = cli, Pid = 1, State = RunnerStatus.Waiting,
                Since = DateTimeOffset.UtcNow, SessionId = Session1, SessionCreated = sessionCreated,
            });
        }
        return Cli.Offline(dirs) with
        {
            Variables = new Dictionary<string, string?> { ["PATH"] = fake.Directory },
            Processes = host,
            TeamExecutable = "/opt/team/team",
        };
    }

    [Fact]
    public async Task Attach_opens_the_cli_on_the_agent_session_with_the_runner_environment_and_returns_its_exit_code()
    {
        using var fake = FakeCliPath.Create("claude");
        var host = new FakeHost { Files = files, OnRun = _ => 7 };

        var res = await Cli.RunAsync(CommandEnv(fake, host), ["attach", "be-dev"]);

        Assert.Equal(7, res.ExitCode);
        var run = Assert.Single(host.Interactive);
        Assert.Equal(fake.ExecutablePath("claude"), run.FileName);
        Assert.Equal(["--resume", Session1], run.Arguments.Take(2));
        Assert.Contains("opus", run.Arguments);
        Assert.Contains(run.Arguments, a => a.Contains("/opt/team/team", StringComparison.Ordinal));
        Assert.Equal(dirs.Project, run.WorkingDirectory);
        Assert.Equal("be-dev", run.Environment["TEAM_AGENT"]);
        Assert.Equal("1", run.Environment["AGENT_TEAM_RUNNER"]);
        Assert.Equal(files.Directory, run.Environment["AGENT_TEAM_RUNNER_DIR"]);
        Assert.Equal("01PROJECT", run.Environment["AGENT_TEAM_PROJECT"]);
        Assert.True(host.SessionLockedDuringRun);
        Assert.False(files.IsSessionLocked());
        Assert.Equal(["attached", "detached"], Events());
    }

    /// <summary>008: `team attach` of a Codex agent runs interactive `codex resume &lt;thread&gt;` in the workdir with the runner's flags.</summary>
    [Fact]
    public async Task Attach_of_a_codex_agent_runs_codex_resume_on_its_thread_in_the_workdir()
    {
        using var fake = FakeCliPath.Create("codex");
        var host = new FakeHost { Files = files, OnRun = _ => 3 };

        var res = await Cli.RunAsync(CommandEnv(fake, host, cli: "codex"), ["attach", "be-dev"]);

        Assert.Equal(3, res.ExitCode);
        var run = Assert.Single(host.Interactive);
        Assert.Equal(fake.ExecutablePath("codex"), run.FileName);
        Assert.Equal(["resume", Session1, "-m", "opus"], run.Arguments.Take(4));
        Assert.DoesNotContain("exec", run.Arguments);
        Assert.Contains("sandbox_mode=workspace-write", run.Arguments);
        Assert.Contains("approval_policy=on-request", run.Arguments);
        Assert.Equal(dirs.Project, run.WorkingDirectory);
        Assert.Equal("be-dev", run.Environment["TEAM_AGENT"]);
        Assert.True(host.SessionLockedDuringRun);
    }

    [Fact]
    public async Task Attach_now_during_a_turn_asks_the_runner_to_interrupt_it_and_opens_after()
    {
        using var fake = FakeCliPath.Create("claude");
        var host = new FakeHost { Files = files };
        var env = CommandEnv(fake, host);
        var turn = files.TryLockSession()!;

        var attach = Task.Run(() => Cli.RunAsync(env, ["attach", "be-dev", "--now"]));
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (files.ReadInterrupt() is null)
        {
            Assert.True(DateTime.UtcNow < deadline, "no interrupt request");
            await Task.Delay(10);
        }
        Assert.Empty(host.Interactive);
        turn.Dispose();
        var res = await attach.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(0, res.ExitCode);
        Assert.Equal("attach", files.ReadInterrupt()!.By);
        Assert.Contains(AttachSession.Interrupting, res.Out, StringComparison.Ordinal);
        Assert.Single(host.Interactive);
    }

    [Fact]
    public async Task Attach_without_a_runner_is_agent_not_found()
    {
        using var fake = FakeCliPath.Create("claude");
        var host = new FakeHost { Files = files };

        var res = await Cli.RunAsync(CommandEnv(fake, host, runner: false), ["attach", "be-dev"]);

        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.AgentNotFound), res.ExitCode);
        Assert.Contains("team up be-dev", res.Error, StringComparison.Ordinal);
        Assert.Empty(host.Interactive);
    }

    [Fact]
    public async Task Attach_before_the_first_turn_created_the_session_is_refused()
    {
        using var fake = FakeCliPath.Create("claude");
        var host = new FakeHost { Files = files };

        var res = await Cli.RunAsync(CommandEnv(fake, host, sessionCreated: false), ["attach", "be-dev"]);

        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ValidationError), res.ExitCode);
        Assert.Contains("no session yet: send be-dev a message and let its first turn run, then attach", res.Error, StringComparison.Ordinal);
        Assert.Empty(host.Interactive);
        Assert.False(files.IsSessionLocked());
    }

    [Fact]
    public async Task Attach_with_the_cli_missing_from_path_is_refused()
    {
        using var fake = FakeCliPath.Create("copilot");
        var host = new FakeHost { Files = files };

        var res = await Cli.RunAsync(CommandEnv(fake, host), ["attach", "be-dev"]);

        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ValidationError), res.ExitCode);
        Assert.Contains("claude", res.Error, StringComparison.Ordinal);
        Assert.Contains("team doctor", res.Error, StringComparison.Ordinal);
        Assert.Empty(host.Interactive);
    }

    [Fact]
    public async Task Attach_refuses_the_dotnet_host_as_team_executable()
    {
        using var fake = FakeCliPath.Create("claude");
        var host = new FakeHost { Files = files };

        var res = await Cli.RunAsync(CommandEnv(fake, host) with { TeamExecutable = "/usr/share/dotnet/dotnet" }, ["attach", "be-dev"]);

        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ValidationError), res.ExitCode);
        Assert.Contains("not dotnet run", res.Error, StringComparison.Ordinal);
        Assert.Empty(host.Interactive);
        Assert.False(files.IsSessionLocked());
    }
}
