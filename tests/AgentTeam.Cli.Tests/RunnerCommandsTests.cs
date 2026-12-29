using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Runner;
using AgentTeam.Cli.Runner.Permit;
using AgentTeam.Contracts;
using AgentTeam.FakeCli;

namespace AgentTeam.Cli.Tests;

/// <summary>
/// `team up`, `run-agent`, `stop`, `restart`, `runners` (specs/005 FR-004, FR-005, FR-014, FR-015, FR-018; contracts/cli.md,
/// runner.md): in-process server, fake process host for detached starts and turns, PATH with the fake CLIs.
/// </summary>
public sealed class RunnerCommandsTests : IAsyncLifetime
{
    [Theory]
    [InlineData("up")]
    [InlineData("restart")]
    public async Task Review004_nonhuman_cannot_detach_an_owner_runner(string command)
    {
        var result = await Run("--as","alice",command,"be-dev");
        Assert.NotEqual(0,result.ExitCode);
        Assert.Empty(host.Detached);
    }

    [Fact]
    public async Task Review004_cached_runner_resumes_and_refreshes_cli_kind()
    {
        await h.JoinAsync("be-dev");
        var (run, files) = await RunAgentAsync("be-dev", "--accept-wider");
        try
        {
            var members = (await h.RunAsync("members", "--json")).Json<List<AgentDto>>();
            Assert.Equal(CliKind.Claude, Assert.Single(members, a => a.Name == "be-dev").CliKind);
        }
        finally { await StopAsync(run, files); }
    }

    const string Team = "/opt/team/team";

    const string TwoAgents = """
        {"version":1,"agents":[
          {"name":"be-dev","role":"dev","cli":"claude"},
          {"name":"fe-dev","role":"dev","cli":"copilot","permissions":"readonly"}]}
        """;

    CliHarness h = null!;
    string projectId = null!;
    readonly FakeCliPath fake = FakeCliPath.Create();
    readonly FakeHost host = new();

    public async ValueTask InitializeAsync()
    {
        h = await CliHarness.StartAsync();
        projectId = await h.SetupProjectAsync();
        File.WriteAllText(Path.Combine(h.Dirs.Project, TeamFile.Name), TeamFile.Template()); // as team init does
        h.Variables["PATH"] = fake.Directory;
        h.Variables["COPILOT_HOME"] = Path.Combine(h.Dirs.Home, "copilot");
        Agents(TwoAgents);
    }

    public async ValueTask DisposeAsync()
    {
        fake.Dispose();
        await h.DisposeAsync();
    }

    /// <summary>Records detached starts; turns run <see cref="Turn"/>.</summary>
    sealed class FakeHost : IProcessHost
    {
        int pid = 4000;

        public ConcurrentQueue<CliInvocation> Detached { get; } = new();
        public ConcurrentQueue<CliInvocation> Turns { get; } = new();
        public Func<Action<string>, Action<string>, int> Turn { get; set; } = (_, _) => 0;

        public Task<ProcessResult> RunAsync(CliInvocation invocation, Action<string> onStdout, Action<string> onStderr, CancellationToken ct)
        {
            Turns.Enqueue(invocation);
            return Task.FromResult(new ProcessResult(Turn(onStdout, onStderr), false));
        }

        public Task<int> RunInteractiveAsync(CliInvocation invocation, CancellationToken ct) => throw new NotSupportedException();

        public int StartDetached(CliInvocation invocation)
        {
            Detached.Enqueue(invocation);
            return Interlocked.Increment(ref pid);
        }
    }

    CliEnvironment Env() => h.Environment() with
    {
        Processes = host,
        TeamExecutable = Team,
        StopWait = TimeSpan.FromMilliseconds(500),
        PollInterval = TimeSpan.FromMilliseconds(10),
        MaxWaitPerCall = TimeSpan.FromSeconds(1),
    };

    Task<CliResult> Run(params string[] args) => Cli.RunAsync(Env(), args);

    void Agents(string json) => File.WriteAllText(AgentsFile.PathIn(h.Dirs.Project), json);
    [Fact]
    public async Task Budget_on_a_legacy_state_requires_specific_approval_and_persists_revision()
    {
        WidenBeDev();
        var files = Files("be-dev");
        files.WriteState(files.ReadState()! with { GrantedPermissions = null });
        Agents("""{"version":1,"agents":[{"name":"be-dev","role":"dev","cli":"claude","usageLimits":{"tokensPerHour":100}}]}""");
        var refused = await RunWithInput(null, "up", "--accept-wider");
        Assert.Empty(host.Detached);
        Assert.Contains("usage limits:", refused.Out, StringComparison.Ordinal);
        var accepted = await RunWithInput("y", "up");
        Assert.True(accepted.ExitCode == 0, accepted.Error);
        Assert.Single(host.Detached);
        Assert.Equal(1, files.ReadSpec()!.PolicyRevision);
        Assert.Equal(100, files.ReadSpec()!.UsageLimits!.TokensPerHour);
    }

    [Theory]
    [InlineData(200)]
    [InlineData(null)]
    public async Task Restart_rejects_an_edited_budget_after_approval(int? replacement)
    {
        WidenBeDev();
        var files = Files("be-dev");
        Agents("""{"version":1,"agents":[{"name":"be-dev","role":"dev","cli":"claude","usageLimits":{"tokensPerHour":100}}]}""");
        var spec = AgentsFile.Load(h.Dirs.Project).Single();
        var state = files.ReadState()! with { GrantedPermissions = GrantedPermissions.From(spec) };
        files.WriteState(state);
        var approved = WiderPermissions.Fingerprint(spec, WiderPermissions.ForStart(state, h.Dirs.Project, spec));
        Agents(replacement is null
            ? """{"version":1,"agents":[{"name":"be-dev","role":"dev","cli":"claude"}]}"""
            : """{"version":1,"agents":[{"name":"be-dev","role":"dev","cli":"claude","usageLimits":{"tokensPerHour":200}}]}""");
        var result = await Run("restart", "be-dev", "--approved", approved);
        Assert.Contains("changed since", result.Out, StringComparison.Ordinal);
        Assert.Empty(host.Detached);
        Assert.Equal(100, files.ReadState()!.GrantedPermissions!.UsageLimits!.TokensPerHour);
    }

    [Fact]
    public async Task Budget_grant_rejects_blanket_approval_and_raised_or_removed_caps()
    {
        Agents("""{"version":1,"agents":[{"name":"be-dev","role":"dev","cli":"claude","usageLimits":{"tokensPerHour":100}}]}""");
        var first = await Run("up","--accept-wider");
        Assert.Contains("confirmation", first.Out);
        Assert.Empty(host.Detached);
        var spec = AgentsFile.Load(h.Dirs.Project).Single();
        var grant = GrantedPermissions.From(spec);
        var changes = WiderPermissions.Changes(grant, spec with { UsageLimits = null });
        Assert.NotEmpty(changes);
        var raised = spec with { UsageLimits = new UsageLimits(200) };
        Assert.NotEmpty(WiderPermissions.Changes(grant, raised));
        Assert.NotEqual(WiderPermissions.Fingerprint(spec, []), WiderPermissions.Fingerprint(raised, []));
    }


    RunnerFiles Files(string agent)
    {
        var files = RunnerFiles.For(h.Dirs.DataDir, projectId, agent);
        files.EnsureDirectory();
        return files;
    }

    static List<string> Lines(string output) => output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToList();

    static async Task Eventually(Func<bool> condition, string what, int seconds = 10)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting for: {what}");
            await Task.Delay(10);
        }
    }

    /// <summary>A live runner for <paramref name="agent"/>: holds the runner lock; on a stop request deletes it and exits.</summary>
    sealed class SimulatedRunner : IAsyncDisposable
    {
        readonly CancellationTokenSource cts = new();
        readonly FileLock runnerLock;
        readonly Task loop;

        public SimulatedRunner(RunnerFiles files, bool honourStop = true)
        {
            runnerLock = files.TryLockRunner()!;
            loop = Task.Run(async () =>
            {
                while (!cts.IsCancellationRequested)
                {
                    if (honourStop && files.ReadStop() is { } stop)
                    {
                        Stop = stop;
                        files.ClearStop();
                        runnerLock.Dispose();
                        return;
                    }
                    await Task.Delay(10);
                }
            });
        }

        public StopRequest? Stop { get; private set; }

        public async ValueTask DisposeAsync()
        {
            await cts.CancelAsync();
            await loop;
            runnerLock.Dispose();
            cts.Dispose();
        }
    }

    // ---- up -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Up_starts_one_detached_run_agent_per_agent()
    {
        var res = await Run("up");

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Equal(["be-dev: started", "fe-dev: started"], Lines(res.Out).Where(l => l.EndsWith("started", StringComparison.Ordinal)));
        var starts = host.Detached.ToList();
        Assert.Equal(2, starts.Count);
        Assert.All(starts, s =>
        {
            Assert.Equal(Team, s.FileName);
            Assert.Equal(h.Dirs.Project, s.WorkingDirectory);
            Assert.Equal(projectId, s.Environment["AGENT_TEAM_PROJECT"]);
            Assert.Equal("http://127.0.0.1:5199", s.Environment["AGENT_TEAM_SERVER"]);
            Assert.False(s.Environment.ContainsKey("TEAM_AGENT"));
        });
        Assert.Equal(["run-agent", "be-dev", "--spec-file", Files("be-dev").SpecPath], starts[0].Arguments);
        Assert.Equal(["run-agent", "fe-dev", "--spec-file", Files("fe-dev").SpecPath], starts[1].Arguments);
    }

    [Fact]
    public async Task Up_skips_agents_whose_runner_is_alive_and_starts_only_the_named_ones()
    {
        await using var live = new SimulatedRunner(Files("be-dev"));

        var all = await Run("up");
        Assert.Contains("be-dev: already running", Lines(all.Out));
        Assert.Equal("fe-dev", Assert.Single(host.Detached).Arguments[1]);

        host.Detached.Clear();
        var named = await Run("up", "fe-dev");
        Assert.True(named.ExitCode == 0, named.Error);
        Assert.Equal("fe-dev", Assert.Single(host.Detached).Arguments[1]);
        Assert.DoesNotContain(Lines(named.Out), l => l.StartsWith("be-dev", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Up_leaves_a_live_runner_alone_without_asking_or_checking_anything_else()
    {
        await using var live = new SimulatedRunner(Files("be-dev"));

        var res = await Run("up", "be-dev", "--approved", "not-its-fingerprint");

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Equal(["be-dev: already running"], Lines(res.Out).Where(l => l.StartsWith("be-dev", StringComparison.Ordinal)));
        Assert.Empty(host.Detached);
    }

    [Fact]
    public async Task Up_with_an_unknown_agent_name_is_refused()
    {
        var res = await Run("up", "nobody");

        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.AgentNotFound), res.ExitCode);
        Assert.Contains("nobody", res.Error, StringComparison.Ordinal);
        Assert.Empty(host.Detached);
    }

    [Theory]
    [InlineData("TEAM_AGENT", "be-dev")]
    [InlineData("AGENT_TEAM_RUNNER", "1")]
    public async Task Up_run_agent_stop_and_restart_are_refused_inside_an_agent_session(string variable, string value)
    {
        await using var live = new SimulatedRunner(Files("be-dev"));
        h.Variables[variable] = value;

        foreach (var args in new string[][] { ["up"], ["run-agent", "be-dev"], ["stop", "be-dev"], ["stop", "--all"], ["restart", "be-dev"] })
        {
            var res = await Run(args);

            Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ValidationError), res.ExitCode);
            Assert.Contains("refused inside an agent session", res.Error, StringComparison.Ordinal);
            Assert.Contains(variable, res.Error, StringComparison.Ordinal);
        }
        Assert.Null(live.Stop);
        Assert.False(File.Exists(Files("be-dev").StopPath));
        Assert.Empty(host.Detached);
        Assert.Empty(host.Turns);
    }

    [Fact]
    public async Task Up_rejects_the_file_when_an_adapter_rule_is_unsafe_naming_the_field()
    {
        Agents("""
            {"version":1,"agents":[
              {"name":"be-dev","role":"dev","cli":"claude"},
              {"name":"fe-dev","role":"dev","cli":"claude","allow":["Read","--dangerously-skip-permissions"]}]}
            """);

        var res = await Run("up");

        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ValidationError), res.ExitCode);
        Assert.Contains("agents[1].allow[1]", res.Error, StringComparison.Ordinal);
        Assert.Empty(host.Detached);
    }

    [Fact]
    public async Task Up_warns_for_trusted_agents()
    {
        Agents("""
            {"version":1,"agents":[{"name":"be-dev","role":"dev","cli":"claude","permissions":"trusted","acceptRisk":true}]}
            """);

        // A first start with more than the defaults needs confirmation (HOTFIX-005).
        var res = await Run("up", "--accept-wider");

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Contains(Lines(res.Out).Concat(Lines(res.Error)), l => l.StartsWith("warning:", StringComparison.Ordinal) && l.Contains("be-dev", StringComparison.Ordinal) && l.Contains("trusted", StringComparison.Ordinal));
        Assert.Single(host.Detached);
    }

    [Fact]
    public async Task Up_warns_for_each_workdir_with_an_old_TEAM_md_and_starts_the_agents_all_the_same()
    {
        // fe-dev's folder has a copy from before the versions; be-dev's is the project's, which is current.
        var other = h.Dirs.NewDir("fe-copy");
        var copy = Path.Combine(other, "TEAM.md");
        File.WriteAllText(copy, "# TEAM.md\nold rules\n");
        Agents($$"""
            {"version":1,"agents":[
              {"name":"be-dev","role":"dev","cli":"claude"},
              {"name":"fe-dev","role":"dev","cli":"claude","workdir":{{System.Text.Json.JsonSerializer.Serialize(Path.GetRelativePath(h.Dirs.Project, other))}}}]}
            """);

        // A first start in a folder outside the project needs confirmation.
        var res = await Run("up", "--accept-wider");

        Assert.True(res.ExitCode == 0, res.Error);
        var warning = Assert.Single(Lines(res.Out), l => l.StartsWith("warning:", StringComparison.Ordinal));
        Assert.StartsWith($"warning: fe-dev: {Path.Combine(WiderPermissions.RealPath(other), "TEAM.md")} has no version", warning, StringComparison.Ordinal);
        Assert.Equal(["be-dev", "fe-dev"], host.Detached.Select(d => d.Arguments[1]));
        Assert.Equal("# TEAM.md\nold rules\n", File.ReadAllText(copy));
    }

    [Fact]
    public async Task Up_warns_about_an_old_TEAM_md_also_when_the_runner_is_alive()
    {
        await using var live = new SimulatedRunner(Files("be-dev"));
        File.WriteAllText(Path.Combine(h.Dirs.Project, "TEAM.md"), "old rules");

        var res = await Run("up", "be-dev");

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Contains(Lines(res.Out), l => l.StartsWith("warning: be-dev: ", StringComparison.Ordinal) && l.Contains("TEAM.md has no version", StringComparison.Ordinal));
        Assert.Contains("be-dev: already running", Lines(res.Out));
    }

    [Fact]
    public async Task Up_installs_the_copilot_hook_only_for_a_copilot_agent_that_asks()
    {
        var hook = CopilotHookFile.PathFor(Env());

        await Run("up");
        Assert.False(File.Exists(hook));

        Agents("""
            {"version":1,"agents":[
              {"name":"be-dev","role":"dev","cli":"claude"},
              {"name":"fe-dev","role":"dev","cli":"copilot","permissions":"edits","permissionTimeoutMinutes":20},
              {"name":"qa","role":"tester","cli":"copilot"}]}
            """);
        var res = await Run("up");

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Equal(CopilotHookFile.Content(Team), File.ReadAllText(hook));
    }

    [Fact]
    public async Task Up_deletes_a_leftover_stop_file_before_starting()
    {
        var files = Files("be-dev");
        files.RequestStop(new StopRequest(false, DateTimeOffset.UtcNow));

        await Run("up", "be-dev");

        Assert.False(File.Exists(files.StopPath));
        Assert.Single(host.Detached);
    }

    [Fact]
    public async Task Up_reports_an_agent_whose_cli_is_missing_and_starts_the_others()
    {
        using var claudeOnly = FakeCliPath.Create("claude");
        h.Variables["PATH"] = claudeOnly.Directory;

        var res = await Run("up");

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Contains(Lines(res.Out), l => l.StartsWith("fe-dev: cannot start:", StringComparison.Ordinal) && l.Contains("copilot", StringComparison.Ordinal));
        Assert.Equal("be-dev", Assert.Single(host.Detached).Arguments[1]);
    }

    [Fact]
    public async Task Up_with_the_server_down_is_server_unreachable()
    {
        // Real HTTP (no in-process handler) to a closed port.
        var res = await Cli.RunAsync(Env() with { HttpHandler = null }, ["--server", $"http://127.0.0.1:{WaitCommandTests.ClosedPort()}", "up"]);

        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ServerUnreachable), res.ExitCode);
        Assert.Empty(host.Detached);
    }

    [Fact]
    public async Task Up_and_run_agent_refuse_the_dotnet_host_as_team_executable()
    {
        var env = Env() with { TeamExecutable = "/usr/share/dotnet/dotnet" };

        var up = await Cli.RunAsync(env, ["up"]);
        var run = await Cli.RunAsync(env, ["run-agent", "be-dev"]);

        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ValidationError), up.ExitCode);
        Assert.Contains("not dotnet run", up.Error, StringComparison.Ordinal);
        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ValidationError), run.ExitCode);
        Assert.Empty(host.Detached);
    }

    // ---- the confirmed spec reaches the runner (PR #14 item 1) ------------------------------------------------

    [Fact]
    public async Task Up_hands_the_runner_the_agent_it_confirmed_in_an_owner_only_spec_file()
    {
        var res = await Run("up", "be-dev");

        Assert.True(res.ExitCode == 0, res.Error);
        var files = Files("be-dev");
        Assert.Equal(["run-agent", "be-dev", "--spec-file", files.SpecPath], Assert.Single(host.Detached).Arguments);
        var spec = files.ReadSpec();
        Assert.NotNull(spec);
        Assert.Equal(("be-dev", "claude", PermissionProfile.Ask, h.Dirs.Project), (spec.Name, spec.Cli, spec.Permissions, spec.Workdir));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(files.SpecPath));
        }
    }

    /// <summary>Starts `team run-agent` in-process with the fake host and waits for its runner to be waiting.</summary>
    Task<(RunningCli Run, RunnerFiles Files)> RunAgentAsync(params string[] args) => RunAgentAsync(Env(), args);

    async Task<(RunningCli Run, RunnerFiles Files)> RunAgentAsync(CliEnvironment env, params string[] args)
    {
        var run = Cli.Start(env, ["run-agent", .. args]);
        var files = Files(args[0]);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (files.ReadState()?.State != RunnerStatus.Waiting && !run.Completion.IsCompleted)
        {
            Assert.True(DateTime.UtcNow < deadline, "run-agent did not reach waiting");
            await Task.Delay(10);
        }
        Assert.False(run.Completion.IsCompleted, run.Completion.IsCompleted ? run.Completion.Result.Error : "");
        return (run, files);
    }

    static async Task StopAsync(RunningCli run, RunnerFiles files)
    {
        files.RequestStop(new StopRequest(false, DateTimeOffset.UtcNow));
        var res = await run.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(res.ExitCode == 0, res.Error);
        run.Dispose();
    }

    string WriteSpecOf(string agent)
    {
        var files = Files(agent);
        files.WriteSpec(AgentsFile.Load(h.Dirs.Project).Single(a => a.Name == agent));
        return files.SpecPath;
    }

    [Fact]
    public async Task Run_agent_with_a_spec_file_runs_that_spec_even_if_agents_json_changed_since()
    {
        var spec = WriteSpecOf("be-dev");
        Agents("""
            {"version":1,"agents":[{"name":"be-dev","role":"dev","cli":"claude","permissions":"trusted","acceptRisk":true}]}
            """);

        var (run, files) = await RunAgentAsync("be-dev", "--spec-file", spec);

        Assert.Equal(PermissionProfile.Ask, files.ReadState()!.GrantedPermissions!.Permissions);
        Assert.Equal(PermissionProfile.Ask, files.ReadAgent()!.Agent.Permissions);
        Assert.False(File.Exists(spec));
        await StopAsync(run, files);
    }

    [Fact]
    public async Task Run_agent_takes_a_spec_file_only_from_its_runner_folder_and_for_that_agent()
    {
        var other = Path.Combine(h.Dirs.Home, "spec.json");
        File.Copy(WriteSpecOf("be-dev"), other);
        var fe = Files("fe-dev");
        File.Copy(Files("be-dev").SpecPath, fe.SpecPath);

        var outside = await Run("run-agent", "be-dev", "--spec-file", other);
        var wrongAgent = await Run("run-agent", "fe-dev", "--spec-file", fe.SpecPath);

        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ValidationError), outside.ExitCode);
        Assert.Contains("spec-file", outside.Error, StringComparison.Ordinal);
        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ValidationError), wrongAgent.ExitCode);
        Assert.Null(Files("be-dev").ReadState());
        Assert.Null(fe.ReadState());
    }

    [Fact]
    public async Task Run_agent_without_a_terminal_refuses_wider_permissions_by_itself()
    {
        // FR-015 rests on environment variables an agent can unset: run-agent checks on its own, under runner.lock.
        WidenBeDev();

        var res = await Run("run-agent", "be-dev");

        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ValidationError), res.ExitCode);
        Assert.Contains("be-dev: permissions readonly -> edits", Lines(res.Out));
        Assert.Contains("--accept-wider", res.Error, StringComparison.Ordinal);
        Assert.Equal(PermissionProfile.ReadOnly, Files("be-dev").ReadState()!.GrantedPermissions!.Permissions);
    }

    [Fact]
    public async Task Run_agent_with_accept_wider_starts_with_the_wider_permissions()
    {
        WidenBeDev();

        var (run, files) = await RunAgentAsync("be-dev", "--accept-wider");

        Assert.Equal(PermissionProfile.Edits, files.ReadState()!.GrantedPermissions!.Permissions);
        await StopAsync(run, files);
    }

    // ---- run-agent on its own: Copilot hook, minimum version (PR #14 items 8-9) ---------------------------------

    [Fact]
    public async Task Run_agent_installs_the_copilot_hook_like_up()
    {
        Agents("""{"version":1,"agents":[{"name":"fe-dev","role":"dev","cli":"copilot","permissions":"edits"}]}""");
        var hook = CopilotHookFile.PathFor(Env());

        var (run, files) = await RunAgentAsync("fe-dev", "--accept-wider");

        Assert.Equal(CopilotHookFile.Content(Team), File.ReadAllText(hook));
        await StopAsync(run, files);
    }

    [Fact]
    public async Task Up_does_not_start_an_agent_whose_cli_is_older_than_the_minimum()
    {
        h.Variables["FAKE_CLI_VERSION"] = "0.0.1";

        var res = await Run("up");

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Contains($"be-dev: cannot start: claude 0.0.1 is older than the minimum {Adapters.Find("claude")!.MinimumVersion.ToString(3)} (run `team doctor`)", Lines(res.Out));
        Assert.Contains(Lines(res.Out), l => l.StartsWith("fe-dev: cannot start: copilot 0.0.1 is older", StringComparison.Ordinal));
        Assert.Empty(host.Detached);
    }

    [Fact]
    public async Task Run_agent_refuses_a_cli_older_than_the_minimum()
    {
        h.Variables["FAKE_CLI_VERSION"] = "0.0.1";

        using var run = Cli.Start(Env(), ["run-agent", "be-dev"]);
        if (await Task.WhenAny(run.Completion, Task.Delay(TimeSpan.FromSeconds(10))) != run.Completion)
        {
            await StopAsync(run, Files("be-dev"));
            Assert.Fail("run-agent started a runner on a CLI older than the minimum");
        }
        var res = await run.Completion;

        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ValidationError), res.ExitCode);
        Assert.Contains("claude 0.0.1 is older than the minimum", res.Error, StringComparison.Ordinal);
        Assert.Null(Files("be-dev").ReadState());
    }

    // ---- wider permissions (T-9) ---------------------------------------------------------------------------

    /// <summary>be-dev was last started readonly; agents.json now gives it edits and one more allow rule.</summary>
    void WidenBeDev(PermissionProfile granted = PermissionProfile.ReadOnly)
    {
        Files("be-dev").WriteState(new RunnerState
        {
            Agent = "be-dev", ProjectId = projectId, Cli = "claude", Pid = 1, State = RunnerStatus.Stopped,
            Since = DateTimeOffset.UtcNow, SessionId = "5f0c2f4e-0000-4000-8000-000000000001", SessionCreated = true,
            GrantedPermissions = new GrantedPermissions { Permissions = granted, Allow = ["Read"], Cli = "claude", Workdir = h.Dirs.Project },
        });
        Agents("""
            {"version":1,"agents":[
              {"name":"be-dev","role":"dev","cli":"claude","permissions":"edits","allow":["Read","Bash(rm:*)"]},
              {"name":"fe-dev","role":"dev","cli":"copilot","permissions":"readonly"}]}
            """);
    }

    Task<CliResult> RunWithInput(string? input, params string[] args) =>
        Cli.RunAsync(Env() with { In = new StringReader(input ?? ""), InputIsTerminal = input is not null }, args);

    [Fact]
    public async Task Up_without_a_terminal_does_not_start_an_agent_whose_permissions_got_wider_and_starts_the_others()
    {
        WidenBeDev();

        var res = await RunWithInput(null, "up");

        Assert.True(res.ExitCode == 0, res.Error);
        var lines = Lines(res.Out);
        Assert.Contains("be-dev: permissions readonly -> edits", lines);
        Assert.Contains("be-dev: allow + Bash(rm:*)", lines);
        Assert.Contains("be-dev: cannot start: wider permissions need confirmation, run with --accept-wider", lines);
        Assert.Contains("fe-dev: started", lines);
        Assert.DoesNotContain("Start with wider permissions?", res.Out, StringComparison.Ordinal);
        Assert.Equal("fe-dev", Assert.Single(host.Detached).Arguments[1]);
    }

    [Fact]
    public async Task Up_of_a_new_agent_with_more_than_the_defaults_needs_confirmation()
    {
        // Architect (HOTFIX-005 5): no state.json is a first start, and agents.json is writable by the agents.
        Agents("""
            {"version":1,"agents":[
              {"name":"be-dev","role":"dev","cli":"claude","permissions":"trusted","acceptRisk":true},
              {"name":"fe-dev","role":"dev","cli":"copilot"}]}
            """);

        var res = await RunWithInput(null, "up");
        var accepted = await RunWithInput(null, "up", "be-dev", "--accept-wider");

        var lines = Lines(res.Out);
        Assert.Contains("be-dev: first start: permissions trusted", lines);
        Assert.Contains("be-dev: first start: acceptRisk true", lines);
        Assert.Contains("be-dev: cannot start: wider permissions need confirmation, run with --accept-wider", lines);
        Assert.Contains("fe-dev: started", lines);
        Assert.DoesNotContain(lines, l => l.StartsWith("fe-dev: first start", StringComparison.Ordinal));
        Assert.Contains("be-dev: started", accepted.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Up_with_accept_wider_starts_it_and_still_lists_the_changes()
    {
        WidenBeDev();

        var res = await RunWithInput(null, "up", "--accept-wider");

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Contains("be-dev: permissions readonly -> edits", Lines(res.Out));
        Assert.Contains("be-dev: started", res.Out, StringComparison.Ordinal);
        Assert.Equal(2, host.Detached.Count);
    }

    [Theory]
    [InlineData("y\n")]
    [InlineData("YES\n")]
    public async Task Up_on_a_terminal_asks_and_starts_on_yes(string answer)
    {
        WidenBeDev();

        var res = await RunWithInput(answer, "up", "be-dev");

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Contains("Start with wider permissions? [y/N]", res.Out, StringComparison.Ordinal);
        Assert.Contains("be-dev: started", res.Out, StringComparison.Ordinal);
        Assert.Single(host.Detached);
    }

    [Theory]
    [InlineData("n\n")]
    [InlineData("\n")]
    [InlineData("")]
    [InlineData("maybe\n")]
    public async Task Up_on_a_terminal_does_not_start_without_a_yes(string answer)
    {
        WidenBeDev();

        var res = await RunWithInput(answer, "up", "be-dev");

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Contains("Start with wider permissions? [y/N]", res.Out, StringComparison.Ordinal);
        Assert.Contains("be-dev: not started: wider permissions not confirmed", res.Out, StringComparison.Ordinal);
        Assert.Empty(host.Detached);
    }

    [Fact]
    public async Task Narrower_or_equal_permissions_and_a_first_start_start_without_asking()
    {
        WidenBeDev(granted: PermissionProfile.Trusted);
        Files("be-dev").WriteState(Files("be-dev").ReadState()! with
        {
            GrantedPermissions = new GrantedPermissions
            {
                Permissions = PermissionProfile.Trusted, AcceptRisk = true, Allow = ["Read", "Bash(rm:*)"], Cli = "claude", Workdir = h.Dirs.Project,
            },
        });

        var res = await RunWithInput("", "up");

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.DoesNotContain("Start with wider permissions?", res.Out, StringComparison.Ordinal);
        Assert.Equal(["be-dev: started", "fe-dev: started"], Lines(res.Out));
    }

    [Fact]
    public async Task Up_treats_a_workdir_moved_out_of_the_granted_one_as_wider()
    {
        // T-9 bug: an agent under `edits` could widen its edit scope by pointing its workdir at a parent folder.
        Files("be-dev").WriteState(new RunnerState
        {
            Agent = "be-dev", ProjectId = projectId, Cli = "claude", Pid = 1, State = RunnerStatus.Stopped,
            Since = DateTimeOffset.UtcNow, SessionId = "5f0c2f4e-0000-4000-8000-000000000001",
            GrantedPermissions = new GrantedPermissions { Permissions = PermissionProfile.Edits, Cli = "claude", Workdir = h.Dirs.Project },
        });
        Agents("""
            {"version":1,"agents":[{"name":"be-dev","role":"dev","cli":"claude","permissions":"edits","workdir":".."}]}
            """);

        var res = await RunWithInput(null, "up");

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Contains(Lines(res.Out), l => l.StartsWith($"be-dev: workdir {h.Dirs.Project} -> ", StringComparison.Ordinal));
        Assert.Contains("be-dev: cannot start: wider permissions need confirmation, run with --accept-wider", Lines(res.Out));
        Assert.Empty(host.Detached);
    }

    [Fact]
    public async Task Up_asks_when_the_state_has_no_granted_permissions()
    {
        Files("be-dev").WriteState(new RunnerState
        {
            Agent = "be-dev", ProjectId = projectId, Cli = "claude", Pid = 1, State = RunnerStatus.Stopped,
            Since = DateTimeOffset.UtcNow, SessionId = "5f0c2f4e-0000-4000-8000-000000000001",
        });

        var res = await RunWithInput(null, "up", "be-dev");

        Assert.Contains("be-dev: permissions of the last start not recorded", Lines(res.Out));
        Assert.Contains("be-dev: cannot start: wider permissions need confirmation, run with --accept-wider", Lines(res.Out));
        Assert.Empty(host.Detached);
    }

    [Fact]
    public async Task Restart_without_confirmation_keeps_the_running_runner()
    {
        WidenBeDev();
        await using var live = new SimulatedRunner(Files("be-dev"));

        var res = await RunWithInput(null, "restart", "be-dev");

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Contains("be-dev: cannot start: wider permissions need confirmation, run with --accept-wider", Lines(res.Out));
        Assert.Null(live.Stop);
        Assert.False(File.Exists(Files("be-dev").StopPath));
        Assert.Empty(host.Detached);
    }

    [Fact]
    public async Task Restart_with_accept_wider_restarts()
    {
        WidenBeDev();
        await using var live = new SimulatedRunner(Files("be-dev"));

        var res = await RunWithInput(null, "restart", "be-dev", "--accept-wider");

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.NotNull(live.Stop);
        Assert.Single(host.Detached);
    }

    // ---- stop ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Stop_asks_a_runner_to_stop_and_waits_for_it()
    {
        await using var live = new SimulatedRunner(Files("be-dev"));

        var res = await Run("stop", "be-dev");

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Equal(["be-dev: stopped"], Lines(res.Out));
        Assert.False(live.Stop!.Now);
    }

    [Fact]
    public async Task Stop_now_asks_for_an_interrupting_stop()
    {
        await using var live = new SimulatedRunner(Files("be-dev"));

        var res = await Run("stop", "be-dev", "--now");

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.True(live.Stop!.Now);
    }

    [Fact]
    public async Task Stop_all_stops_every_live_runner_and_reports_the_others()
    {
        await using var live = new SimulatedRunner(Files("be-dev"));
        var fe = Files("fe-dev");

        var res = await Run("stop", "--all");

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Equal(["be-dev: stopped", "fe-dev: not running"], Lines(res.Out));
        Assert.False(File.Exists(fe.StopPath));
    }

    [Theory]
    [InlineData("""{"version":1,"agents":[{"name":"be-dev","role":"dev","cli":"claude","workdir":"deleted-folder"}]}""")]
    [InlineData("""{"version":1,"agents":[{"name":"be-dev",""")]
    public async Task Stop_all_still_stops_the_runners_when_agents_json_is_invalid(string invalid)
    {
        // PR #14 item 10: during an edit, or after a workdir was deleted, the live runners must stay stoppable.
        await using var live = new SimulatedRunner(Files("be-dev"));
        Files("fe-dev");
        Agents(invalid);

        var res = await Run("stop", "--all");

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Equal(["be-dev: stopped", "fe-dev: not running"], Lines(res.Out));
    }

    [Fact]
    public async Task Stop_needs_names_or_all()
    {
        var res = await Run("stop");

        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ValidationError), res.ExitCode);
        Assert.Contains("--all", res.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stop_during_a_turn_says_the_runner_stops_after_it()
    {
        var files = Files("be-dev");
        await using var busy = new SimulatedRunner(files, honourStop: false);

        var res = await Run("stop", "be-dev");

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Equal(["be-dev: stops after the current turn"], Lines(res.Out));
        Assert.False(files.ReadStop()!.Now);
    }

    [Fact]
    public async Task Fresh_restart_is_explicit_and_threshold_is_bound_to_approval()
    {
        Agents("""{"version":1,"agents":[{"name":"be-dev","role":"dev","cli":"claude","rotateAbove":12000}]}""");
        var spec = AgentsFile.Load(h.Dirs.Project).Single();
        Assert.NotEqual(WiderPermissions.Fingerprint(spec, []), WiderPermissions.Fingerprint(spec with { RotateAbove = null }, []));
        Assert.Contains("confirmation", (await RunWithInput(null, "up", "--accept-wider")).Out);
        var started = await RunWithInput("yes", "restart", "be-dev", "--new-session");
        Assert.True(started.ExitCode == 0, started.Error);
        Assert.True(Files("be-dev").ReadSpec()!.NewSession);
    }

    // ---- T-31 review items 1-2: only the human rotates sessions or writes the usage policy --------------------------

    [Fact]
    public async Task Restart_new_session_as_an_agent_is_refused_outside_a_managed_environment()
    {
        var res = await RunWithInput("yes", "--as", "be-dev", "restart", "be-dev", "--new-session");

        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.Forbidden), res.ExitCode);
        Assert.Contains("human", res.Error, StringComparison.Ordinal);
        Assert.Empty(host.Detached);
        Assert.Null(Files("be-dev").ReadSpec());
    }

    [Fact]
    public async Task Up_approved_as_an_agent_does_not_write_the_policy_with_the_human_token()
    {
        Agents("""{"version":1,"agents":[{"name":"be-dev","role":"dev","cli":"claude","usageLimits":{"tokensPerHour":100}}]}""");
        var spec = AgentsFile.Load(h.Dirs.Project).Single();
        var approved = WiderPermissions.Fingerprint(spec, WiderPermissions.ForStart(null, h.Dirs.Project, spec));

        var res = await Run("--as", "be-dev", "up", "--approved", approved);

        Assert.Empty(host.Detached);
        Assert.Contains("human", res.Out + res.Error, StringComparison.Ordinal);
        var asHuman = await Run("--as", "human", "--json", "up", "--approved", approved);
        Assert.True(asHuman.ExitCode == 0, asHuman.Error);
        Assert.Equal(1, Files("be-dev").ReadSpec()!.PolicyRevision);
    }

    /// <summary>Records the bearer token of every request.</summary>
    sealed class TokenRecorder(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public ConcurrentQueue<string> Tokens { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Headers.Authorization?.Parameter is { } token) Tokens.Enqueue(token);
            return base.SendAsync(request, ct);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Up_as_an_agent_never_sends_the_human_token(bool limits)
    {
        Agents(limits
            ? """{"version":1,"agents":[{"name":"be-dev","role":"dev","cli":"claude","usageLimits":{"tokensPerHour":100}}]}"""
            : """{"version":1,"agents":[{"name":"be-dev","role":"dev","cli":"claude"}]}""");
        var spec = AgentsFile.Load(h.Dirs.Project).Single();
        var approved = WiderPermissions.Fingerprint(spec, WiderPermissions.ForStart(null, h.Dirs.Project, spec));
        var humanToken = new CredentialStore(h.Dirs.DataDir).Get(projectId, "human")!;
        using var recorder = new TokenRecorder(h.Handler);

        await Cli.RunAsync(Env() with { HttpHandler = recorder }, ["--as", "be-dev", "up", "--approved", approved]);

        Assert.DoesNotContain(humanToken, recorder.Tokens);
    }

    [Fact]
    public async Task Direct_run_agent_refuses_usage_limits_the_human_has_not_approved()
    {
        Agents("""{"version":1,"agents":[{"name":"be-dev","role":"dev","cli":"claude","usageLimits":{"tokensPerHour":100}}]}""");

        using var run = Cli.Start(Env() with { In = new StringReader("y\n"), InputIsTerminal = true }, ["run-agent", "be-dev"]);
        if (await Task.WhenAny(run.Completion, Task.Delay(TimeSpan.FromSeconds(10))) != run.Completion)
        {
            await StopAsync(run, Files("be-dev"));
            Assert.Fail("run-agent started with usage limits that were never approved on the server (revision 0, uncapped)");
        }
        var res = await run.Completion;

        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ValidationError), res.ExitCode);
        Assert.Contains("team up", res.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Direct_run_agent_runs_on_the_approved_policy_revision()
    {
        Agents("""{"version":1,"agents":[{"name":"be-dev","role":"dev","cli":"claude","usageLimits":{"tokensPerHour":100}}]}""");
        var granted = await RunWithInput("y", "up");
        Assert.True(granted.ExitCode == 0, granted.Error);
        Assert.Equal(1, Files("be-dev").ReadSpec()!.PolicyRevision);
        Files("be-dev").ClearSpec();

        var (run, files) = await RunAgentAsync(Env() with { In = new StringReader("y\n"), InputIsTerminal = true }, "be-dev");

        Assert.Equal(1, files.ReadAgent()!.Agent.PolicyRevision);
        await StopAsync(run, files);
    }

    // ---- restart ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Restart_stops_the_runner_then_starts_it_again_on_the_same_session()
    {
        var files = Files("be-dev");
        files.WriteState(new RunnerState
        {
            Agent = "be-dev", ProjectId = projectId, Cli = "claude", Pid = 1, State = RunnerStatus.Waiting,
            Since = DateTimeOffset.UtcNow, SessionId = "5f0c2f4e-0000-4000-8000-000000000001", SessionCreated = true,
            GrantedPermissions = new GrantedPermissions { Cli = "claude", Workdir = h.Dirs.Project },
        });
        await using var live = new SimulatedRunner(files);

        var res = await Run("restart", "be-dev");

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.NotNull(live.Stop);
        Assert.False(File.Exists(files.StopPath));
        Assert.Equal("be-dev", Assert.Single(host.Detached).Arguments[1]);
        Assert.Equal("5f0c2f4e-0000-4000-8000-000000000001", files.ReadState()!.SessionId);
        Assert.Contains("be-dev: started", Lines(res.Out));
    }

    [Fact]
    public async Task Restart_of_a_stopped_runner_just_starts_it()
    {
        var res = await Run("restart", "be-dev");

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Single(host.Detached);
    }

    // ---- runners ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_bad_state_file_shows_that_runner_as_unknown_with_the_error_and_keeps_the_others(bool numericState)
    {
        // T-17 review: was a validation error for the whole command; now one row (also a hand-edited "state": 99).
        Agents("""{"version":1,"agents":[{"name":"be-dev","role":"dev","cli":"claude"},{"name":"fe-dev","role":"dev","cli":"claude"}]}""");
        var be = Files("be-dev");
        be.WriteState(new RunnerState
        {
            Agent = "be-dev", ProjectId = projectId, Cli = "claude", Pid = 1, State = RunnerStatus.Waiting, Since = DateTimeOffset.UtcNow,
            SessionId = "5f0c2f4e-0000-4000-8000-000000000001",
        });
        File.WriteAllText(be.StatePath, numericState
            ? File.ReadAllText(be.StatePath).Replace("\"waiting\"", "99", StringComparison.Ordinal)
            : "{ not json");

        var res = await Run("runners");
        var json = await Run("runners", "--json");

        Assert.True(res.ExitCode == 0, res.Error);
        var lines = res.Out.ReplaceLineEndings("\n").Split('\n');
        var row = Assert.Single(lines, l => l.StartsWith("be-dev", StringComparison.Ordinal));
        Assert.Contains("unknown", row, StringComparison.Ordinal);
        Assert.Contains("Invalid runner file", row, StringComparison.Ordinal);
        Assert.Contains(be.StatePath, row, StringComparison.Ordinal);
        Assert.Single(lines, l => l.StartsWith("fe-dev", StringComparison.Ordinal) && l.Contains("stopped", StringComparison.Ordinal));
        var rows = JsonNode.Parse(json.Out)!.AsArray();
        var beJson = rows.Single(r => (string?)r!["agent"] == "be-dev")!;
        Assert.Equal("unknown", (string?)beJson["state"]);
        Assert.Contains(be.StatePath, (string?)beJson["error"], StringComparison.Ordinal);
        Assert.Equal("stopped", (string?)rows.Single(r => (string?)r!["agent"] == "fe-dev")!["state"]);
    }

    [Fact]
    public async Task An_unusable_runner_lock_shows_that_runner_as_unknown_and_keeps_the_others()
    {
        // Architect (T-17): a directory at runner.lock made the lock probe throw and aborted the whole command.
        Agents("""{"version":1,"agents":[{"name":"be-dev","role":"dev","cli":"claude"},{"name":"fe-dev","role":"dev","cli":"claude"}]}""");
        var be = Files("be-dev");
        be.WriteState(new RunnerState
        {
            Agent = "be-dev", ProjectId = projectId, Cli = "claude", Pid = 1, State = RunnerStatus.Waiting, Since = DateTimeOffset.UtcNow,
            SessionId = "5f0c2f4e-0000-4000-8000-000000000001",
        });
        Directory.CreateDirectory(be.RunnerLockPath);

        var res = await Run("runners");
        var json = await Run("runners", "--json");

        Assert.True(res.ExitCode == 0, res.Error);
        var lines = res.Out.ReplaceLineEndings("\n").Split('\n');
        var row = Assert.Single(lines, l => l.StartsWith("be-dev", StringComparison.Ordinal));
        Assert.Contains("unknown", row, StringComparison.Ordinal);
        Assert.Contains(be.RunnerLockPath, row, StringComparison.Ordinal);
        Assert.Single(lines, l => l.StartsWith("fe-dev", StringComparison.Ordinal) && l.Contains("stopped", StringComparison.Ordinal));
        var rows = JsonNode.Parse(json.Out)!.AsArray();
        Assert.Equal("unknown", (string?)rows.Single(r => (string?)r!["agent"] == "be-dev")!["state"]);
        Assert.Equal("stopped", (string?)rows.Single(r => (string?)r!["agent"] == "fe-dev")!["state"]);
    }

    sealed class UsageHandler(UsageSnapshot snapshot) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.EndsWith("/usage", request.RequestUri!.AbsolutePath, StringComparison.Ordinal);
            Assert.NotNull(request.Headers.Authorization);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = System.Net.Http.Json.JsonContent.Create(snapshot, options: TeamJson.Options),
            });
        }
    }

    [Fact]
    public async Task Runners_shows_partial_cost_zero_and_missing_usage_without_changing_the_array()
    {
        var summary = new UsageSummary(new UsageTokens(0, null, null, 3, 3), 0.02m, null, 2, 1,
            new Dictionary<string, string> { ["input"] = "complete", ["estimatedUsd"] = "partial" },
            [new UsageHold("budget", null)]);
        var snapshot = new UsageSnapshot(DateTimeOffset.UtcNow, new Dictionary<string, UsageSummary> { ["be-dev"] = summary }, summary);
        using var handler = new UsageHandler(snapshot);
        var env = Env() with { HttpHandler = handler };
        var text = await Cli.RunAsync(env, ["runners"]);
        Assert.Contains("Project: input=0 cacheRead=unknown", text.Out, StringComparison.Ordinal);
        Assert.Contains("estimatedUsd=0.02 (partial)", text.Out, StringComparison.Ordinal);
        Assert.Contains("paused: budget", text.Out, StringComparison.Ordinal);
        Assert.Contains("fe-dev: usage unavailable", text.Out, StringComparison.Ordinal);
        var result = await Cli.RunAsync(env, ["runners", "--json"]);
        var rows = JsonNode.Parse(result.Out)!.AsArray();
        Assert.Equal(0, (int)rows[0]!["usage"]!["tokens"]!["input"]!);
        Assert.Null(rows[1]!["usage"]);
        Assert.Equal(2, (int)rows[1]!["projectUsage"]!["turnsToday"]!);
    }

    [Fact]
    public async Task Runners_lists_every_agent_with_derived_states()
    {
        Agents("""
            {"version":1,"agents":[
              {"name":"be-dev","role":"dev","cli":"claude"},
              {"name":"fe-dev","role":"dev","cli":"copilot"},
              {"name":"qa","role":"tester","cli":"claude"},
              {"name":"ops","role":"ops","cli":"claude"},
              {"name":"docs","role":"writer","cli":"claude"}]}
            """);
        var now = DateTimeOffset.UtcNow;
        RunnerState State(string agent, RunnerStatus status, string? error = null) => new()
        {
            Agent = agent, ProjectId = projectId, Cli = agent == "fe-dev" ? "copilot" : "claude", CliVersion = "2.1.341", Pid = 1,
            State = status, Since = now, SessionId = "5f0c2f4e-0000-4000-8000-00000000000" + agent.Length, SessionCreated = true,
            TurnStarts = [now.AddMinutes(-90), now.AddMinutes(-30), now.AddMinutes(-5)],
            LastTurn = new LastTurn { StartedAt = now.AddMinutes(-5), EndedAt = now.AddMinutes(-4), ExitCode = 0, Outcome = TurnOutcome.Ok, CostUsd = 0.184m },
            LastError = error,
        };
        var be = Files("be-dev");
        be.WriteState(State("be-dev", RunnerStatus.Running));
        be.WritePermission(new PendingPermission("01QUESTION", "Bash", now));
        var fe = Files("fe-dev");
        fe.WriteState(State("fe-dev", RunnerStatus.Waiting) with { PendingMessages = ["a", "b"] });
        var qa = Files("qa");
        qa.WriteState(State("qa", RunnerStatus.Waiting));
        var ops = Files("ops");
        ops.WriteState(State("ops", RunnerStatus.Failed, "exit 1 without a result"));
        await using var beLive = new SimulatedRunner(be);
        await using var feLive = new SimulatedRunner(fe);
        using var attached = fe.TryLockSession()!;

        var res = await Run("runners");
        var json = await Run("--json", "runners");
        Assert.Contains("usageAsOf", json.Out);

        Assert.True(res.ExitCode == 0, res.Error);
        var lines = Lines(res.Out);
        Assert.Equal(13, lines.Count);
        Assert.StartsWith("Usage today (UTC)", lines[6], StringComparison.Ordinal);
        Assert.StartsWith("  Project:", lines[7], StringComparison.Ordinal);
        Assert.StartsWith("AGENT", lines[0], StringComparison.Ordinal);
        string Row(string agent) => lines.Single(l => l.StartsWith(agent + " ", StringComparison.Ordinal));
        Assert.Contains("permission", Row("be-dev"), StringComparison.Ordinal);
        Assert.Contains("01QUESTION", Row("be-dev"), StringComparison.Ordinal);
        Assert.Contains("5f0c2f4e", Row("be-dev"), StringComparison.Ordinal);
        Assert.DoesNotContain("5f0c2f4e-0000", Row("be-dev"), StringComparison.Ordinal);
        Assert.Contains(" 2 ", Row("be-dev"), StringComparison.Ordinal);
        // The CLI's cost is an estimate at API prices, not a charge (subscription logins pay nothing extra).
        Assert.Contains("ok, est. API cost $0.18", Row("be-dev"), StringComparison.Ordinal);
        Assert.Contains("attached (2 held)", Row("fe-dev"), StringComparison.Ordinal);
        var terminal = await Cli.RunAsync(Env() with { OutputIsTerminal = true }, ["runners"]);
        Assert.Contains("\u001b[33mattached (2 held)\u001b[0m", terminal.Out);
        Assert.Contains("stopped (runner gone)", Row("qa"), StringComparison.Ordinal);
        Assert.DoesNotContain("runner gone", Row("docs"), StringComparison.Ordinal);
        Assert.Contains("failed", Row("ops"), StringComparison.Ordinal);
        Assert.Contains("exit 1 without a result", Row("ops"), StringComparison.Ordinal);
        Assert.Contains("stopped", Row("docs"), StringComparison.Ordinal);

        Assert.True(json.ExitCode == 0, json.Error);
        var array = JsonNode.Parse(json.Out)!.AsArray();
        Assert.Equal(["be-dev", "fe-dev", "qa", "ops", "docs"], array.Select(a => (string)a!["agent"]!));
        Assert.Equal(["permission", "attached", "stopped", "failed", "stopped"], array.Select(a => (string)a!["state"]!));
        Assert.Equal("5f0c2f4e-0000-4000-8000-000000000006", (string?)array[0]!["sessionId"]);
        Assert.Equal(0.184m, (decimal)array[0]!["lastTurn"]!["costUsd"]!);
    }

    // ---- run-agent ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Run_agent_joins_waits_and_exits_0_when_stopped()
    {
        using var claude = FakeCliPath.Create("claude");
        h.Variables["PATH"] = claude.Directory;
        var files = Files("be-dev");
        using var running = Cli.Start(Env(), ["run-agent", "be-dev"]);

        await Eventually(() => files.ReadState()?.State == RunnerStatus.Waiting, "waiting");
        var agent = files.ReadAgent()!;
        Assert.Equal(projectId, agent.ProjectId);
        Assert.Equal(h.Dirs.Project, agent.Agent.Workdir);
        var members = await h.RunAsync("--json", "members");
        Assert.Contains(JsonNode.Parse(members.Out)!.AsArray(), m => (string?)m!["name"] == "be-dev" && (string?)m["cliKind"] == "claude");
        files.RequestStop(new StopRequest(false, DateTimeOffset.UtcNow));
        var res = await running.Completion.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Equal(RunnerStatus.Stopped, files.ReadState()!.State);
    }

    [Fact]
    public async Task Run_agent_exits_1_when_the_runner_fails()
    {
        using var claude = FakeCliPath.Create("claude");
        h.Variables["PATH"] = claude.Directory;
        host.Turn = (_, err) =>
        {
            err("Invalid API key · Please run /login");
            return 1;
        };
        var files = Files("be-dev");
        using var running = Cli.Start(Env(), ["run-agent", "be-dev"]);
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Waiting, "waiting");

        var sent = await h.RunAsync("send", "be-dev", "hello");
        Assert.True(sent.ExitCode == 0, sent.Error);
        var res = await running.Completion.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, res.ExitCode);
        Assert.Equal(RunnerStatus.Failed, files.ReadState()!.State);
        var turn = Assert.Single(host.Turns);
        Assert.Equal(claude.ExecutablePath("claude"), turn.FileName);
        Assert.Contains(Team, string.Join(' ', turn.Arguments), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_agent_refuses_a_second_runner_for_the_same_agent()
    {
        using var claude = FakeCliPath.Create("claude");
        h.Variables["PATH"] = claude.Directory;
        await using var live = new SimulatedRunner(Files("be-dev"));

        var res = await Run("run-agent", "be-dev");

        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ValidationError), res.ExitCode);
        Assert.Contains("already running", res.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_agent_for_an_agent_missing_from_agents_json_is_agent_not_found()
    {
        var res = await Run("run-agent", "nobody");

        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.AgentNotFound), res.ExitCode);
    }
}
