using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using AgentTeam.Cli.Client;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>
/// The runner loop (specs/005 FR-006..FR-014, contracts/runner.md): in-process server, fake adapter, fake process host.
/// Timings are scaled down (RunnerTimings); one test pins the spec values.
/// </summary>
public class RunnerLoopTests
{
    [Fact]
    public async Task Quiet_backlog_does_not_trigger_a_turn_or_hide_directives()
    {
        await using var f = await StartAsync(1000);
        using var sender = f.Api("human");
        using var recipient = f.Api("be-dev");
        var ct = TestContext.Current.CancellationToken;
        await recipient.InboxAsync(f.ProjectId, true, 50, ct, managed:true);
        for (var i = 0; i < 500; i++)
            await sender.SendAsync(f.ProjectId, new SendMessageRequest
            {
                To = ["be-dev"], Type = MessageType.Info, Body = "quiet-item", NoWake = true
            }, ct);
        f.Files.WriteState(Previous(f, turnInProgress:true));
        f.Start();
        await Eventually(() => f.State.State == RunnerStatus.Waiting, "waiting");
        Assert.Empty(f.Host.Turns);
        await sender.SendAsync(f.ProjectId, new SendMessageRequest
        {
            To = ["be-dev"], Type = MessageType.Directive, Body = "act now"
        }, ct);
        await Eventually(() => f.Host.Turns.Count > 0, "directive");
        var turn = Assert.Single(f.Host.Turns);
        Assert.Contains("act now", Arg(turn, 4));
        Assert.DoesNotContain("quiet-item", Arg(turn, 4));
        Assert.Equal(500, (await recipient.InboxAsync(f.ProjectId,true,500,ct)).Count);
    }

    const string Server = "http://127.0.0.1:5199";

    static readonly RunnerTimings Fast = new()
    {
        TurnBackoff = [TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100)],
        ServerBackoff = [TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100)],
        RateWindow = TimeSpan.FromSeconds(1),
        TurnTimeoutUnit = TimeSpan.FromMilliseconds(200),
        Poll = TimeSpan.FromMilliseconds(10),
        WaitPerCall = TimeSpan.FromSeconds(1),
        AttachYield = TimeSpan.FromMilliseconds(300),
        PermissionTimeoutUnit = TimeSpan.FromSeconds(10),
    };

    /// <summary>A CLI that turns a request into `fake turn --session-id|--resume &lt;id&gt; -p &lt;prompt&gt;`.</summary>
    sealed class FakeAdapter : ICliAdapter
    {
        public string Cli => "fake";
        public string ExecutableName => "fake";
        public Version MinimumVersion { get; } = new(1, 0, 0);
        public IReadOnlyList<(string Field, string Message)> Validate(AgentSpec agent) => [];
        public Version? ParseVersion(string versionOutput) => null;

        public CliInvocation BuildTurn(TurnRequest r) => new(r.CliExecutable,
            ["turn", r.CreateSession ? "--session-id" : "--resume", r.SessionId, "-p", r.Prompt], r.Agent.Workdir,
            new Dictionary<string, string> { ["FAKE"] = "1" });

        public CliInvocation BuildAttach(TurnRequest r) => throw new NotSupportedException();

        public TurnReport Summarize(IReadOnlyList<string> stdout, IReadOnlyList<string> stderr, int exitCode) => exitCode switch
        {
            0 => new TurnReport { Outcome = TurnOutcome.Ok, CostUsd = 0.01m },
            2 => new TurnReport { Outcome = TurnOutcome.AuthFailed, Error = "auth failed" },
            _ => new TurnReport { Outcome = TurnOutcome.Failed, Error = $"exit {exitCode}" },
        };

        public string? Describe(string stdoutLine) => null;
    }

    /// <summary>Runs each turn with <see cref="Turn"/>; records invocations and the highest number of turns at once.</summary>
    sealed class FakeHost : IProcessHost, IProcessGroupHost
    {
        int running;

        /// <summary>The CLI process each turn reports as started.</summary>
        public static readonly CliProcess Started = new(4242, new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.Zero));
        public ConcurrentDictionary<CliProcess, bool> Alive { get; } = new();
        public ConcurrentQueue<CliProcess> Killed { get; } = new();

        public Task<ProcessResult> RunAsync(CliInvocation invocation, Action<CliProcess> onStarted, Action<string> onStdout,
            Action<string> onStderr, CancellationToken ct)
        {
            onStarted(Started);
            return RunAsync(invocation, onStdout, onStderr, ct);
        }

        public bool IsAlive(CliProcess process) => Alive.ContainsKey(process);

        /// <summary>What EndGroupAsync reports as left in the group; the calls are recorded.</summary>
        public int LeftInGroup { get; set; }
        public ConcurrentQueue<CliProcess> Ended { get; } = new();

        public Task<int> EndGroupAsync(CliProcess process, CancellationToken ct)
        {
            Ended.Enqueue(process);
            return Task.FromResult(LeftInGroup);
        }

        /// <summary>Awaited inside KillAsync: a slow orphan cleanup (the CLI ignores SIGINT for the grace period).</summary>
        public Task KillDelay { get; set; } = Task.CompletedTask;

        public async Task KillAsync(CliProcess process, CancellationToken ct)
        {
            Killed.Enqueue(process);
            await KillDelay.WaitAsync(ct);
            Alive.TryRemove(process, out _);
        }

        public ConcurrentQueue<CliInvocation> Turns { get; } = new();
        public int MaxConcurrent { get; private set; }
        public Func<CliInvocation, CancellationToken, Task<int>> Turn { get; set; } = (_, _) => Task.FromResult(0);

        public async Task<ProcessResult> RunAsync(CliInvocation invocation, Action<string> onStdout, Action<string> onStderr, CancellationToken ct)
        {
            Turns.Enqueue(invocation);
            MaxConcurrent = Math.Max(MaxConcurrent, Interlocked.Increment(ref running));
            try
            {
                onStdout("line from the fake cli");
                onStderr("warning from the fake cli");
                var exit = await Turn(invocation, ct);
                return new ProcessResult(exit, false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return new ProcessResult(130, true);
            }
            finally
            {
                Interlocked.Decrement(ref running);
            }
        }

        public Task<int> RunInteractiveAsync(CliInvocation invocation, CancellationToken ct) => throw new NotSupportedException();
        public int StartDetached(CliInvocation invocation) => throw new NotSupportedException();
    }

    sealed class Fixture : IAsyncDisposable
    {
        readonly CancellationTokenSource cts = new();

        public required CliHarness H { get; init; }
        public required string ProjectId { get; init; }
        public required RunnerFiles Files { get; init; }
        public FakeHost Host { get; } = new();
        public AgentSpec Agent { get; set; } = new() { Name = "be-dev", Role = "dev", Cli = "fake", Workdir = "/work/shop" };
        public RunnerTimings Timings { get; set; } = Fast;
        public Func<CancellationToken, Task<TeamApiClient>>? Connect { get; set; }
        public Task<RunnerExit>? Run { get; private set; }

        public TeamApiClient Api(string agent) =>
            TeamApiClient.Create(H.Environment(), Server, new CredentialStore(H.Dirs.DataDir).Get(ProjectId, agent));

        public RunnerLoop Loop() => new(new RunnerLoopOptions
        {
            Files = Files,
            Agent = new RunnerAgent(ProjectId, Server, Agent),
            Adapter = new FakeAdapter(),
            Host = Host,
            Connect = Connect ?? (_ => Task.FromResult(Api("be-dev"))),
            TeamExecutable = "/opt/team/team",
            CliExecutable = "/usr/bin/fake",
            Timings = Timings,
        });

        public void Start() => Run = Task.Run(() => Loop().RunAsync(cts.Token));

        /// <summary>A real permission question, as permit sends it: from the agent to human in perm-&lt;agent&gt;.</summary>
        public async Task<MessageDto> QuestionAsync()
        {
            using var agent = Api("be-dev");
            return await agent.SendAsync(ProjectId, new SendMessageRequest
            {
                To = ["human"], Type = MessageType.Question, Thread = "perm-be-dev",
                Body = "Permission request from be-dev (fake): Bash rm x in /w. Answer yes or no.",
            }, CancellationToken.None);
        }

        /// <summary>human answers in perm-be-dev, replying to <paramref name="replyTo"/>.</summary>
        public async Task<MessageDto> AnswerAsync(string replyTo, string body, string thread = "perm-be-dev", string from = "human")
        {
            using var human = Api(from);
            return await human.SendAsync(ProjectId, new SendMessageRequest
            {
                To = ["be-dev"], Type = MessageType.Answer, Thread = thread, ReplyTo = replyTo, Body = body,
            }, CancellationToken.None);
        }

        public async Task SendAsync(string body)
        {
            var res = await H.RunAsync("send", "be-dev", body);
            Assert.True(res.ExitCode == 0, res.Error);
        }

        public RunnerState State => Files.ReadState()!;

        public List<JsonObject> Log() => File.Exists(Files.LogPath)
            ? File.ReadAllLines(Files.LogPath).Select(l => (JsonObject)JsonNode.Parse(l)!).ToList()
            : [];

        public List<string> Events() => Log().Where(e => (string?)e["kind"] == "runner").Select(e => (string)e["event"]!).ToList();

        public async Task<RunnerExit> StopAsync(bool now = false)
        {
            Files.RequestStop(new StopRequest(now, DateTimeOffset.UtcNow));
            return await Run!.WaitAsync(TimeSpan.FromSeconds(10));
        }

        public async ValueTask DisposeAsync()
        {
            if (Run is { IsCompleted: false })
            {
                Files.RequestStop(new StopRequest(true, DateTimeOffset.UtcNow));
                try
                {
                    await Run.WaitAsync(TimeSpan.FromSeconds(10));
                }
                catch (TimeoutException)
                {
                    await cts.CancelAsync();
                }
            }
            cts.Dispose();
            await H.DisposeAsync();
        }
    }

    static async Task<Fixture> StartAsync(int messagesPerMinute = 60)
    {
        var h = await CliHarness.StartAsync(messagesPerMinute);
        var pid = await h.SetupProjectAsync();
        await h.JoinAsync("be-dev");
        var files = RunnerFiles.For(h.Dirs.DataDir, pid, "be-dev");
        return new Fixture { H = h, ProjectId = pid, Files = files };
    }

    static async Task Eventually(Func<bool> condition, string what, int seconds = 10)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting for: {what}");
            await Task.Delay(10);
        }
    }

    static async Task EventuallyAsync(Func<Task<bool>> condition, string what, int seconds = 10)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting for: {what}");
            await Task.Delay(10);
        }
    }

    static string Arg(CliInvocation inv, int i) => inv.Arguments[i];

    [Fact]
    public void Default_timings_are_the_spec_values()
    {
        var t = new RunnerTimings();

        Assert.Equal([TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2)], t.TurnBackoff);
        Assert.Equal([TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(8)], t.ServerBackoff);
        Assert.Equal(3, t.MaxConsecutiveFailures);
        Assert.Equal(TimeSpan.FromMinutes(60), t.RateWindow);
        Assert.Equal(TimeSpan.FromMinutes(1), t.TurnTimeoutUnit);
        Assert.Equal(TimeSpan.FromSeconds(1), t.Poll);
        Assert.Equal(TimeSpan.FromSeconds(60), t.WaitPerCall);
        Assert.Equal(TimeSpan.FromSeconds(10), t.AttachYield);
        Assert.Equal(TimeSpan.FromSeconds(30), t.AttachRefresh);
        Assert.Equal(TimeSpan.FromMinutes(5), t.AttachNotice);
        Assert.Equal(TimeSpan.FromMinutes(1), t.PermissionTimeoutUnit);
        Assert.Equal(TimeSpan.FromSeconds(10), t.Heartbeat);
    }

    [Fact]
    public async Task Usage_receipt_replays_after_restart_without_launching_another_child()
    {
        await using var f = await StartAsync();
        var ct = TestContext.Current.CancellationToken;
        using var api = f.Api("be-dev");
        var id = Ulid.NewUlid().ToString();
        var start = new AttemptStart("fake", "s", true);
        await api.StartAttemptAsync(f.ProjectId, "be-dev", id, start, ct);
        var receipt = new AttemptFinish(DateTimeOffset.UtcNow, "completed", "s", new(1,2,0,3,6));
        await api.FinishAttemptAsync(f.ProjectId, "be-dev", id, receipt, ct);
        f.Files.WriteState(new RunnerState
        {
            Agent = "be-dev", ProjectId = f.ProjectId, Cli = "fake", Pid = 1, State = RunnerStatus.Stopped,
            SessionId = "s", Since = DateTimeOffset.UtcNow, Usage = new(id, start, receipt),
        });
        f.Start();
        await Eventually(() => f.State is { State: RunnerStatus.Waiting, Usage: null }, "receipt acknowledged");
        Assert.Empty(f.Host.Turns);
        Assert.Equal(1, (await api.UsageAsync(f.ProjectId, ct)).Agents["be-dev"].TurnsLastHour);
    }

    [Fact]
    public async Task Restart_recovers_a_pending_attempt_after_the_human_changes_policy()
    {
        await using var f = await StartAsync();
        var ct = TestContext.Current.CancellationToken;
        using var runner = f.Api("be-dev");
        using var human = f.Api("human");
        var id = Ulid.NewUlid().ToString();
        var old = Previous(f, turnInProgress: true);
        var start = new AttemptStart("fake", old.SessionId, false, 0);
        Assert.True((await runner.StartAttemptAsync(f.ProjectId, "be-dev", id, start, ct)).Admitted);
        f.Files.WriteState(old with { Usage = new(id, start) });
        var approved = await human.SetPolicyAsync(f.ProjectId, "be-dev", new(0, null, RotateAbove: 100), ct);
        f.Agent = f.Agent with { PolicyRevision = approved.Revision, RotateAbove = approved.RotateAbove };

        // Changing policy must not make an old revision or another session valid for this ID.
        await Assert.ThrowsAsync<CliException>(() => runner.StartAttemptAsync(f.ProjectId, "be-dev", id, start, ct));
        await Assert.ThrowsAsync<CliException>(() => runner.StartAttemptAsync(f.ProjectId, "be-dev", id,
            start with { PolicyRevision = approved.Revision, Session = "different" }, ct));

        f.Start();

        await Eventually(() => f.State.State is RunnerStatus.Waiting or RunnerStatus.Failed, "recovery settles");
        Assert.Equal(RunnerStatus.Waiting, f.State.State);
        Assert.Null(f.State.Usage);
        Assert.Empty(f.Host.Turns);
        // Never launched: retired without charging a turn (T-31 round 2, review 1).
        Assert.Equal(0, (await runner.UsageAsync(f.ProjectId, ct)).Agents["be-dev"].TurnsLastHour);
        await f.SendAsync("resume work");
        await Eventually(() => f.Host.Turns.Count == 1 && f.State.State == RunnerStatus.Waiting, "next turn");
    }

    [Fact]
    public async Task A_lost_held_reply_leaves_a_retired_attempt_that_restart_drops_before_admitting_a_new_one()
    {
        await using var f = await StartAsync();
        await f.H.JoinAsync("fe-dev");
        var ct = TestContext.Current.CancellationToken;
        using var runner = f.Api("be-dev");
        using var sibling = f.Api("fe-dev");
        using var human = f.Api("human");
        f.Agent = f.Agent with { Cli = "claude" };
        var old = Previous(f, cli: "claude");
        var id = Ulid.NewUlid().ToString();
        var start = new AttemptStart("claude", old.SessionId, false);
        Assert.True((await runner.StartAttemptAsync(f.ProjectId, "be-dev", id, start, ct)).Admitted);
        // A sibling hits the Claude limit: the replay of be-dev's reservation is held, and the server retires it.
        var other = Ulid.NewUlid().ToString();
        await sibling.StartAttemptAsync(f.ProjectId, "fe-dev", other, new("claude", "other", true), ct);
        await sibling.FinishAttemptAsync(f.ProjectId, "fe-dev", other, new AttemptFinish(DateTimeOffset.UtcNow, "failed", ClaudeLimit: true), ct);
        Assert.False((await runner.StartAttemptAsync(f.ProjectId, "be-dev", id, start, ct)).Admitted);
        // That held reply never reached the runner: its state still has the unlaunched reservation.
        f.Files.WriteState(old with { Usage = new(id, start) });
        await human.ClearClaudeLimitAsync(f.ProjectId, ct);
        await f.SendAsync("queued work");

        f.Start();

        await Eventually(() => f.State.State == RunnerStatus.Failed || f.State.State == RunnerStatus.Waiting && f.Host.Turns.Count == 1,
            "queued work runs on a new attempt");
        Assert.Equal(RunnerStatus.Waiting, f.State.State);
        Assert.Contains("queued work", Arg(Assert.Single(f.Host.Turns), 4), StringComparison.Ordinal);
        Assert.Null(f.State.Usage);
    }

    // ---- T-31 round 2 review ------------------------------------------------------------------------------------

    async Task<(UsagePolicy Policy, TeamApiClient Human)> DailyCapAsync(Fixture f)
    {
        var human = f.Api("human");
        var policy = await human.SetPolicyAsync(f.ProjectId, "be-dev", new(0, new(TokensPerDay: 100)), TestContext.Current.CancellationToken);
        f.Agent = f.Agent with { Cli = "codex", PolicyRevision = policy.Revision, UsageLimits = policy.Limits };
        return (policy, human);
    }

    [Fact]
    public async Task Restart_retires_an_unlaunched_reservation_without_charging_a_turn()
    {
        await using var f = await StartAsync();
        var ct = TestContext.Current.CancellationToken;
        var (policy, human) = await DailyCapAsync(f);
        using var _ = human;
        var old = Previous(f, cli: "codex");
        f.Files.WriteState(old with { Usage = new(Ulid.NewUlid().ToString(), new("codex", old.SessionId, false, policy.Revision)) });

        f.Start();

        await Eventually(() => f.State.State is RunnerStatus.Waiting or RunnerStatus.Failed, "settled");
        Assert.Equal(RunnerStatus.Waiting, f.State.State);
        Assert.Null(f.State.Usage);
        Assert.Empty(f.Host.Turns);
        var summary = (await human.UsageAsync(f.ProjectId, ct)).Agents["be-dev"];
        Assert.Equal(0, summary.TurnsToday);
        Assert.Empty(summary.Holds);
    }

    [Fact]
    public async Task Restart_reconciles_an_attempt_whose_admitted_and_held_replies_were_both_lost()
    {
        await using var f = await StartAsync();
        await f.H.JoinAsync("fe-dev");
        var ct = TestContext.Current.CancellationToken;
        using var runner = f.Api("be-dev");
        using var sibling = f.Api("fe-dev");
        using var human = f.Api("human");
        f.Agent = f.Agent with { Cli = "claude" };
        var old = Previous(f, cli: "claude");
        var id = Ulid.NewUlid().ToString();
        var start = new AttemptStart("claude", old.SessionId, false);
        f.Files.WriteState(old with { Usage = new(id, start) });
        Assert.True((await runner.StartAttemptAsync(f.ProjectId, "be-dev", id, start, ct)).Admitted);
        var other = Ulid.NewUlid().ToString();
        await sibling.StartAttemptAsync(f.ProjectId, "fe-dev", other, new("claude", "other", true), ct);
        await sibling.FinishAttemptAsync(f.ProjectId, "fe-dev", other, new AttemptFinish(DateTimeOffset.UtcNow, "failed", ClaudeLimit: true), ct);
        Assert.False((await runner.StartAttemptAsync(f.ProjectId, "be-dev", id, start, ct)).Admitted);
        await human.ClearClaudeLimitAsync(f.ProjectId, ct);

        f.Start();

        await Eventually(() => f.State.State is RunnerStatus.Waiting or RunnerStatus.Failed, "recovered");
        Assert.True(f.State.State == RunnerStatus.Waiting, $"{f.State.State} {f.State.LastError}");
        Assert.Null(f.State.Usage);
        await f.SendAsync("next");
        await Eventually(() => f.Host.Turns.Count == 1 && f.State.State == RunnerStatus.Waiting, "next turn on a new attempt");
    }

    [Fact]
    public async Task A_batch_acked_during_an_admission_outage_charges_nothing_after_restart()
    {
        await using var f = await StartAsync();
        var ct = TestContext.Current.CancellationToken;
        var (_, human) = await DailyCapAsync(f);
        using var __ = human;
        using var gate = new StartOutage(f.H.Handler);
        var token = new CredentialStore(f.H.Dirs.DataDir).Get(f.ProjectId, "be-dev");
        f.Connect = _ => Task.FromResult(TeamApiClient.Create(f.H.Environment() with { HttpHandler = gate }, Server, token));
        f.Start();
        await f.SendAsync("work");
        await Eventually(() => gate.Refused >= 1, "admission hits the outage");
        FileLock? attach = null;
        await Eventually(() => (attach = f.Files.TryLockSession()) is not null, "session lock free during admission backoff");
        using (attach)
        {
            using var agent = f.Api("be-dev");
            var inbox = await agent.InboxAsync(f.ProjectId, true, 50, ct);
            await agent.AckAsync(f.ProjectId, [inbox.Single(m => m.Body == "work").Id], ct);
            gate.Down = false;
        }
        await Eventually(() => f.Events().Contains("batch_already_handled"), "batch rechecked under the lock");
        await f.StopAsync();
        f.Files.ClearStop();

        f.Start();

        await Eventually(() => f.State.State is RunnerStatus.Waiting or RunnerStatus.Failed, "settled");
        Assert.Equal(RunnerStatus.Waiting, f.State.State);
        Assert.Empty(f.Host.Turns);
        var summary = (await human.UsageAsync(f.ProjectId, ct)).Agents["be-dev"];
        Assert.Equal(0, summary.TurnsToday);
        Assert.Empty(summary.Holds);
    }

    /// <summary>Context retirements fail as unreachable while <see cref="Down"/>.</summary>
    sealed class RetireOutage(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public volatile bool Down = true;
        public volatile bool Refused;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Down && request.RequestUri!.AbsolutePath.EndsWith("/retire", StringComparison.Ordinal))
            {
                Refused = true;
                throw new HttpRequestException("offline");
            }
            return base.SendAsync(request, ct);
        }
    }

    [Fact]
    public async Task A_context_retirement_cut_off_by_a_stop_is_replayed_on_the_next_start()
    {
        await using var f = await StartAsync();
        var ct = TestContext.Current.CancellationToken;
        using var runner = f.Api("be-dev");
        var id = Ulid.NewUlid().ToString();
        await runner.StartAttemptAsync(f.ProjectId, "be-dev", id, new("fake", "s", false), ct);
        await runner.FinishAttemptAsync(f.ProjectId, "be-dev", id, new AttemptFinish(DateTimeOffset.UtcNow, "completed", "s", ContextTokens: 1000), ct);
        f.Files.WriteState(Previous(f) with { SessionId = "s", ContextTokens = 1000 });
        f.Agent = f.Agent with { NewSession = true };
        using var gate = new RetireOutage(f.H.Handler);
        var token = new CredentialStore(f.H.Dirs.DataDir).Get(f.ProjectId, "be-dev");
        f.Connect = _ => Task.FromResult(TeamApiClient.Create(f.H.Environment() with { HttpHandler = gate }, Server, token));
        f.Start();
        await Eventually(() => gate.Refused, "retirement offline");
        await f.StopAsync();
        Assert.NotEqual("s", f.State.SessionId);
        gate.Down = false;
        f.Files.ClearStop();
        f.Agent = f.Agent with { NewSession = false };

        f.Start();

        await Eventually(() => f.State.State == RunnerStatus.Waiting, "regular restart");
        await EventuallyAsync(async () => (await runner.UsageAsync(f.ProjectId, ct)).Agents["be-dev"].ContextTokens is null,
            "retirement replayed");
    }

    // ---- T-31 round 3: the window between admission and spawn ---------------------------------------------------

    /// <summary>Asks for a graceful stop as soon as an admission reply comes back.</summary>
    sealed class StopOnAdmission(HttpMessageHandler inner, RunnerFiles files) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = await base.SendAsync(request, ct);
            if (response.IsSuccessStatusCode && request.RequestUri!.AbsolutePath.EndsWith("/start", StringComparison.Ordinal))
            {
                files.RequestStop(new StopRequest(false, DateTimeOffset.UtcNow));
            }
            return response;
        }
    }

    [Fact]
    public async Task A_stop_asked_during_admission_launches_nothing_and_charges_nothing()
    {
        await using var f = await StartAsync();
        var ct = TestContext.Current.CancellationToken;
        var (_, human) = await DailyCapAsync(f);
        using var __ = human;
        using var gate = new StopOnAdmission(f.H.Handler, f.Files);
        var token = new CredentialStore(f.H.Dirs.DataDir).Get(f.ProjectId, "be-dev");
        f.Connect = _ => Task.FromResult(TeamApiClient.Create(f.H.Environment() with { HttpHandler = gate }, Server, token));
        f.Start();
        await f.SendAsync("queued work");

        Assert.Equal(RunnerExit.Stopped, await f.Run!.WaitAsync(TimeSpan.FromSeconds(10), ct));
        Assert.Empty(f.Host.Turns);
        Assert.Single(f.State.PendingMessages);
        Assert.Null(f.State.Usage);
        var summary = (await human.UsageAsync(f.ProjectId, ct)).Agents["be-dev"];
        Assert.Equal(0, summary.TurnsToday);
        Assert.Empty(summary.Holds);
    }

    /// <summary>Shuts the runner down (its token) while it reports itself busy, i.e. after admission, before the spawn.</summary>
    sealed class ShutdownOnBusy(HttpMessageHandler inner, CancellationTokenSource shutdown) : DelegatingHandler(inner)
    {
        public volatile bool Interrupted;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/me/status", StringComparison.Ordinal))
            {
                Interrupted = true;
                shutdown.Cancel();
                ct.ThrowIfCancellationRequested();
            }
            return base.SendAsync(request, ct);
        }
    }

    [Fact]
    public async Task A_shutdown_between_admission_and_spawn_charges_nothing_after_restart()
    {
        await using var f = await StartAsync();
        var ct = TestContext.Current.CancellationToken;
        using var runner = f.Api("be-dev");
        var (_, human) = await DailyCapAsync(f);
        using var __ = human;
        using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var gate = new ShutdownOnBusy(f.H.Handler, shutdown);
        var token = new CredentialStore(f.H.Dirs.DataDir).Get(f.ProjectId, "be-dev");
        f.Connect = _ => Task.FromResult(TeamApiClient.Create(f.H.Environment() with { HttpHandler = gate }, Server, token));
        await f.SendAsync("work");
        try
        {
            await f.Loop().RunAsync(shutdown.Token).WaitAsync(TimeSpan.FromSeconds(10), ct);
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
        {
        }
        Assert.True(gate.Interrupted);
        Assert.Empty(f.Host.Turns);
        Assert.False(f.State.Usage?.Launched ?? false);
        var work = Assert.Single(await runner.InboxAsync(f.ProjectId, true, 50, ct));
        await runner.AckAsync(f.ProjectId, [work.Id], ct);
        f.Connect = null;

        f.Start();

        await Eventually(() => f.State.State is RunnerStatus.Waiting or RunnerStatus.Failed, "settled");
        Assert.Equal(RunnerStatus.Waiting, f.State.State);
        Assert.Empty(f.Host.Turns);
        var summary = (await human.UsageAsync(f.ProjectId, ct)).Agents["be-dev"];
        Assert.Equal(0, summary.TurnsToday);
        Assert.Empty(summary.Holds);
    }

    [Fact]
    public async Task A_shutdown_before_spawn_does_not_use_up_the_hourly_turn()
    {
        await using var f = await StartAsync();
        var ct = TestContext.Current.CancellationToken;
        f.Agent = f.Agent with { MaxTurnsPerHour = 1 };
        f.Timings = f.Timings with { RateWindow = TimeSpan.FromHours(1) };
        using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var gate = new ShutdownOnBusy(f.H.Handler, shutdown);
        var token = new CredentialStore(f.H.Dirs.DataDir).Get(f.ProjectId, "be-dev");
        f.Connect = _ => Task.FromResult(TeamApiClient.Create(f.H.Environment() with { HttpHandler = gate }, Server, token));
        await f.SendAsync("queued work");
        try
        {
            await f.Loop().RunAsync(shutdown.Token).WaitAsync(TimeSpan.FromSeconds(10), ct);
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
        {
        }
        Assert.True(gate.Interrupted);
        Assert.Empty(f.Host.Turns);
        Assert.Empty(f.State.TurnStarts);
        f.Connect = null;

        f.Start();

        await Eventually(() => f.State.State is RunnerStatus.Paused or RunnerStatus.Failed || f.Host.Turns.Count > 0, "recovery");
        Assert.Single(f.Host.Turns);
    }

    /// <summary>Asks for a graceful stop once the busy status has reached the server.</summary>
    sealed class StopAfterBusy(HttpMessageHandler inner, RunnerFiles files) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = await base.SendAsync(request, ct);
            if (response.IsSuccessStatusCode && request.RequestUri!.AbsolutePath.EndsWith("/me/status", StringComparison.Ordinal))
            {
                files.RequestStop(new StopRequest(false, DateTimeOffset.UtcNow));
            }
            return response;
        }
    }

    [Fact]
    public async Task A_stop_after_the_busy_status_leaves_the_agent_not_busy()
    {
        await using var f = await StartAsync();
        var ct = TestContext.Current.CancellationToken;
        using var human = f.Api("human");
        using var gate = new StopAfterBusy(f.H.Handler, f.Files);
        var token = new CredentialStore(f.H.Dirs.DataDir).Get(f.ProjectId, "be-dev");
        f.Connect = _ => Task.FromResult(TeamApiClient.Create(f.H.Environment() with { HttpHandler = gate }, Server, token));
        await f.SendAsync("queued work");
        f.Start();

        Assert.Equal(RunnerExit.Stopped, await f.Run!.WaitAsync(TimeSpan.FromSeconds(10), ct));
        Assert.Empty(f.Host.Turns);
        Assert.Empty(f.State.TurnStarts);
        Assert.Null(f.State.Usage);
        Assert.NotEqual(AgentStatus.Busy, (await human.ListAgentsAsync(f.ProjectId, null, ct)).Single(a => a.Name == "be-dev").Status);
    }

    // ---- T-31 round 5: one save at the spawn, timed there -----------------------------------------------------------

    /// <summary>Remembers any state.json read at a clock tick that has the CLI process but an unlaunched attempt.</summary>
    sealed class LaunchObservation(RunnerFiles files) : TimeProvider
    {
        public RunnerState? Mixed;

        public override DateTimeOffset GetUtcNow()
        {
            if (files.ReadState() is { CliProcess: not null, Usage.Launched: false } mixed)
            {
                Mixed = mixed;
            }
            return DateTimeOffset.UtcNow;
        }
    }

    static RunnerLoop WithClock(Fixture f, TimeProvider clock) => new(new RunnerLoopOptions
    {
        Files = f.Files,
        Agent = new RunnerAgent(f.ProjectId, Server, f.Agent),
        Adapter = new FakeAdapter(),
        Host = f.Host,
        Connect = f.Connect ?? (_ => Task.FromResult(f.Api("be-dev"))),
        TeamExecutable = "/opt/team/team",
        CliExecutable = "/usr/bin/fake",
        Timings = f.Timings,
        Time = clock,
    });

    [Fact]
    public async Task The_cli_process_is_never_saved_without_its_launched_attempt()
    {
        await using var f = await StartAsync();
        var clock = new LaunchObservation(f.Files);
        var ct = TestContext.Current.CancellationToken;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(15));
        f.Host.Turn = (_, _) =>
        {
            f.Files.RequestStop(new StopRequest(false, DateTimeOffset.UtcNow));
            return Task.FromResult(0);
        };
        await f.SendAsync("work");

        Assert.Equal(RunnerExit.Stopped, await WithClock(f, clock).RunAsync(cts.Token));

        Assert.Single(f.Host.Turns);
        Assert.True(clock.Mixed is null,
            $"on disk: pid={clock.Mixed?.CliProcess?.Id}, launched={clock.Mixed?.Usage?.Launched}, starts={clock.Mixed?.TurnStarts.Count}");
    }

    sealed class WindowClock : TimeProvider
    {
        public long OffsetSeconds;

        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddSeconds(Interlocked.Read(ref OffsetSeconds));
    }

    /// <summary>The first busy status PUT takes 45 s (on the runner's clock).</summary>
    sealed class SlowBusy(HttpMessageHandler inner, WindowClock clock) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = await base.SendAsync(request, ct);
            if (request.RequestUri!.AbsolutePath.EndsWith("/me/status", StringComparison.Ordinal))
            {
                Interlocked.CompareExchange(ref clock.OffsetSeconds, 45, 0);
            }
            return response;
        }
    }

    [Fact]
    public async Task The_hourly_window_starts_at_the_spawn_not_before_the_busy_status()
    {
        await using var f = await StartAsync();
        var ct = TestContext.Current.CancellationToken;
        f.Agent = f.Agent with { MaxTurnsPerHour = 1 };
        f.Timings = f.Timings with { RateWindow = TimeSpan.FromHours(1) };
        var clock = new WindowClock();
        using var gate = new SlowBusy(f.H.Handler, clock);
        var token = new CredentialStore(f.H.Dirs.DataDir).Get(f.ProjectId, "be-dev");
        f.Connect = _ => Task.FromResult(TeamApiClient.Create(f.H.Environment() with { HttpHandler = gate }, Server, token));
        var launches = new ConcurrentQueue<DateTimeOffset>();
        f.Host.Turn = (_, _) =>
        {
            launches.Enqueue(clock.GetUtcNow());
            return Task.FromResult(0);
        };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        var run = WithClock(f, clock).RunAsync(cts.Token);
        try
        {
            await f.SendAsync("one");
            await Eventually(() => launches.Count == 1 && f.State.State == RunnerStatus.Waiting, "first turn done");
            // 59m30s after the first spawn (whose busy PUT took 45 s).
            Interlocked.Add(ref clock.OffsetSeconds, 3570);
            await f.SendAsync("two");
            await Eventually(() => launches.Count == 2 || f.State.State == RunnerStatus.Paused, "second turn launched or paused");

            Assert.True(launches.Count == 1, $"two spawns {launches.Last() - launches.First()} apart with maxTurnsPerHour=1");
        }
        finally
        {
            f.Files.RequestStop(new StopRequest(false, DateTimeOffset.UtcNow));
            await run.WaitAsync(TimeSpan.FromSeconds(10), ct);
        }
    }

    // ---- T-31 round 6: admission is the last server call before the spawn ------------------------------------------

    /// <summary>Holds the first status reply until <see cref="Release"/>.</summary>
    sealed class HoldBusyReply(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public readonly TaskCompletionSource Busy = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = await base.SendAsync(request, ct);
            if (request.RequestUri!.AbsolutePath.EndsWith("/me/status", StringComparison.Ordinal) && Busy.TrySetResult())
            {
                await Release.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            }
            return response;
        }
    }

    [Fact]
    public async Task A_claude_hold_confirmed_while_reporting_busy_keeps_the_turn_from_spawning()
    {
        await using var f = await StartAsync();
        var ct = TestContext.Current.CancellationToken;
        await f.H.JoinAsync("fe-dev");
        using var sibling = f.Api("fe-dev");
        using var human = f.Api("human");
        f.Agent = f.Agent with { Cli = "claude" };
        var id = Ulid.NewUlid().ToString();
        Assert.True((await sibling.StartAttemptAsync(f.ProjectId, "fe-dev", id, new("claude", "s", false), ct)).Admitted);
        using var gate = new HoldBusyReply(f.H.Handler);
        var token = new CredentialStore(f.H.Dirs.DataDir).Get(f.ProjectId, "be-dev");
        f.Connect = _ => Task.FromResult(TeamApiClient.Create(f.H.Environment() with { HttpHandler = gate }, Server, token));
        await f.SendAsync("queued work");
        f.Start();
        try
        {
            await gate.Busy.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            await sibling.FinishAttemptAsync(f.ProjectId, "fe-dev", id, new AttemptFinish(DateTimeOffset.UtcNow, "failed", ClaudeLimit: true), ct);
            Assert.Single((await human.UsageAsync(f.ProjectId, ct)).Project!.Holds);
            Assert.Empty(f.Host.Turns);
        }
        finally
        {
            gate.Release.TrySetResult();
        }

        await Eventually(() => f.State.State is RunnerStatus.Paused or RunnerStatus.Failed || !f.Host.Turns.IsEmpty, "paused or started");
        Assert.True(f.Host.Turns.IsEmpty, $"launched {f.Host.Turns.Count} CLI after the confirmed hold");
        Assert.Equal(RunnerStatus.Paused, f.State.State);
        Assert.Single(f.State.PendingMessages);
        await EventuallyAsync(async () => (await human.ListAgentsAsync(f.ProjectId, null, ct)).Single(a => a.Name == "be-dev").Status != AgentStatus.Busy,
            "a held turn leaves the agent not busy");
    }

    // ---- T-31 review items 3-6 ---------------------------------------------------------------------------------

    [Fact]
    public async Task Restart_settles_a_launched_attempt_as_incomplete_even_under_a_hold()
    {
        await using var f = await StartAsync();
        var ct = TestContext.Current.CancellationToken;
        using var runner = f.Api("be-dev");
        using var human = f.Api("human");
        var done = Ulid.NewUlid().ToString();
        await runner.StartAttemptAsync(f.ProjectId, "be-dev", done, new("codex", "s", false), ct);
        await runner.FinishAttemptAsync(f.ProjectId, "be-dev", done,
            new AttemptFinish(DateTimeOffset.UtcNow, "completed", "s", new(1, 0, 0, 9, 10)), ct);
        var id = Ulid.NewUlid().ToString();
        var start = new AttemptStart("codex", "s", false);
        Assert.True((await runner.StartAttemptAsync(f.ProjectId, "be-dev", id, start, ct)).Admitted);
        // The human caps the agent below what it already used: a hold arrives while the launched attempt is open.
        var approved = await human.SetPolicyAsync(f.ProjectId, "be-dev", new(0, new UsageLimits(TokensPerHour: 5)), ct);
        Assert.NotEmpty((await human.UsageAsync(f.ProjectId, ct)).Agents["be-dev"].Holds);
        f.Agent = f.Agent with { PolicyRevision = approved.Revision, UsageLimits = approved.Limits };
        f.Files.WriteState(Previous(f, turnInProgress: true) with { SessionId = "s", Usage = new(id, start, Launched: true) });

        f.Start();

        await Eventually(() => f.State.Usage is null, "launched attempt settled");
        // The work the crashed turn did is counted (incomplete), not retired as deferred.
        Assert.Equal(2, (await runner.UsageAsync(f.ProjectId, ct)).Agents["be-dev"].TurnsLastHour);
        Assert.Empty(f.Host.Turns);
    }

    [Fact]
    public async Task A_graceful_stop_during_a_turn_settles_its_usage_before_exiting()
    {
        await using var f = await StartAsync();
        var ct = TestContext.Current.CancellationToken;
        var started = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        f.Host.Turn = async (_, c) =>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(c);
            return 0;
        };
        f.Start();
        await f.SendAsync("work");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);

        f.Files.RequestStop(new StopRequest(false, DateTimeOffset.UtcNow));
        release.SetResult();

        Assert.Equal(RunnerExit.Stopped, await f.Run!.WaitAsync(TimeSpan.FromSeconds(10), ct));
        Assert.Null(f.State.Usage);
        using var runner = f.Api("be-dev");
        Assert.Equal(1, (await runner.UsageAsync(f.ProjectId, ct)).Agents["be-dev"].TurnsLastHour);
    }

    /// <summary>Attempt starts fail as unreachable while <see cref="Down"/>; everything else reaches the server.</summary>
    sealed class StartOutage(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public volatile bool Down = true;
        int refused;

        public int Refused => Volatile.Read(ref refused);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Down && request.RequestUri!.AbsolutePath.EndsWith("/start", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref refused);
                throw new HttpRequestException("connection refused");
            }
            return base.SendAsync(request, ct);
        }
    }

    [Fact]
    public async Task Admission_backoff_frees_the_session_and_rechecks_the_batch_before_launch()
    {
        await using var f = await StartAsync();
        var ct = TestContext.Current.CancellationToken;
        using var gate = new StartOutage(f.H.Handler);
        var token = new CredentialStore(f.H.Dirs.DataDir).Get(f.ProjectId, "be-dev");
        f.Connect = _ => Task.FromResult(TeamApiClient.Create(f.H.Environment() with { HttpHandler = gate }, Server, token));
        f.Start();
        await f.SendAsync("work");
        await Eventually(() => gate.Refused >= 1, "admission hits the outage");

        // Backing off must not keep someone who attaches out of the session.
        FileLock? attach = null;
        await Eventually(() => (attach = f.Files.TryLockSession()) is not null, "session lock free during admission backoff");
        using (attach)
        {
            using var agent = f.Api("be-dev");
            var inbox = await agent.InboxAsync(f.ProjectId, true, 50, ct);
            await agent.AckAsync(f.ProjectId, [inbox.Single(m => m.Body == "work").Id], ct);
            gate.Down = false;
            await Task.Delay(200, ct);
            Assert.Empty(f.Host.Turns);
        }

        await Eventually(() => f.Events().Contains("batch_already_handled"), "batch rechecked under the lock");
        Assert.Empty(f.Host.Turns);
    }

    [Fact]
    public async Task A_rotation_retires_the_old_context_on_the_server_at_once()
    {
        await using var f = await StartAsync();
        var ct = TestContext.Current.CancellationToken;
        using var runner = f.Api("be-dev");
        var id = Ulid.NewUlid().ToString();
        await runner.StartAttemptAsync(f.ProjectId, "be-dev", id, new("fake", "s", false), ct);
        await runner.FinishAttemptAsync(f.ProjectId, "be-dev", id,
            new AttemptFinish(DateTimeOffset.UtcNow, "completed", "s", ContextTokens: 1000), ct);
        Assert.Equal(1000, (await runner.UsageAsync(f.ProjectId, ct)).Agents["be-dev"].ContextTokens);
        f.Files.WriteState(Previous(f, turnInProgress: false) with { SessionId = "s", SessionCreated = true, ContextTokens = 1000 });
        f.Agent = f.Agent with { NewSession = true };

        f.Start();

        await Eventually(() => f.State is { State: RunnerStatus.Waiting, ContextTokens: null } && f.State.SessionId != "s", "rotated");
        await EventuallyAsync(async () => (await runner.UsageAsync(f.ProjectId, ct)).Agents["be-dev"].ContextTokens is null,
            "server shows no context for the retired session");
    }

    [Fact]
    public async Task A_message_runs_one_turn_creating_the_session_and_the_next_resumes_it()
    {
        await using var f = await StartAsync();
        f.Start();
        await Eventually(() => f.Files.ReadState()?.State == RunnerStatus.Waiting, "waiting");

        await f.SendAsync("please build");
        await Eventually(() => f.Host.Turns.Count == 1 && f.State is { State: RunnerStatus.Waiting, SessionCreated: true }, "first turn");
        await f.SendAsync("now test");
        await Eventually(() => f.Host.Turns.Count == 2 && f.State is { State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "second turn done");

        var turns = f.Host.Turns.ToList();
        var session = f.State.SessionId;
        Assert.True(Guid.TryParse(session, out _));
        Assert.Equal(["turn", "--session-id", session], turns[0].Arguments.Take(3));
        Assert.Equal(["turn", "--resume", session], turns[1].Arguments.Take(3));
        Assert.Contains("please build", Arg(turns[0], 4), StringComparison.Ordinal);
        Assert.StartsWith("Read TEAM.md and follow it. You are be-dev", Arg(turns[0], 4), StringComparison.Ordinal);
        Assert.StartsWith("New messages for be-dev:", Arg(turns[1], 4), StringComparison.Ordinal);
        Assert.Contains("now test", Arg(turns[1], 4), StringComparison.Ordinal);
        Assert.Equal("/usr/bin/fake", turns[0].FileName);
        Assert.Equal("be-dev", turns[0].Environment["TEAM_AGENT"]);
        Assert.Equal("1", turns[0].Environment["AGENT_TEAM_RUNNER"]);
        Assert.Equal("1", turns[0].Environment["FAKE"]);
        Assert.Equal(TurnOutcome.Ok, f.State.LastTurn?.Outcome);
        Assert.Equal(0.01m, f.State.LastTurn?.CostUsd);
        Assert.Equal(RunnerExit.Stopped, await f.StopAsync());
    }

    [Fact]
    public async Task The_agent_is_busy_during_a_turn_and_back_to_waiting_after()
    {
        await using var f = await StartAsync();
        using var human = f.Api("human");
        AgentStatus? during = null;
        f.Host.Turn = async (_, ct) =>
        {
            during = (await human.ListAgentsAsync(f.ProjectId, null, ct)).Single(a => a.Name == "be-dev").Status;
            return 0;
        };
        f.Start();

        await f.SendAsync("hi");
        await Eventually(() => f.Host.Turns.Count == 1 && f.State.State == RunnerStatus.Waiting, "turn done");
        await EventuallyAsync(async () => (await human.ListAgentsAsync(f.ProjectId, null, CancellationToken.None))
            .Single(a => a.Name == "be-dev").Status == AgentStatus.Waiting, "waiting status");

        Assert.Equal(AgentStatus.Busy, during);
    }

    /// <summary>Counts the runner's signs of life, and fails them when asked.</summary>
    sealed class Heartbeats(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        int count;
        public int Count => Volatile.Read(ref count);
        public volatile bool Fail;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.EndsWith("/agents/me", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref count);
                if (Fail)
                {
                    throw new HttpRequestException("server away");
                }
            }
            return base.SendAsync(request, ct);
        }
    }

    /// <summary>010 research R5: a crash during a turn leaves "busy" behind; only the signs of life tell it from a long turn.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_runner_shows_signs_of_life_during_a_turn_only_and_a_lost_one_does_not_matter(bool fail)
    {
        await using var f = await StartAsync(1000);
        f.Timings = Fast with { Heartbeat = TimeSpan.FromMilliseconds(20) };
        using var gate = new Heartbeats(f.H.Handler) { Fail = fail };
        var token = new CredentialStore(f.H.Dirs.DataDir).Get(f.ProjectId, "be-dev");
        f.Connect = _ => Task.FromResult(TeamApiClient.Create(f.H.Environment() with { HttpHandler = gate }, Server, token));
        f.Agent = f.Agent with { TurnTimeoutMinutes = 1000 };
        var before = -1;
        f.Host.Turn = async (_, ct) =>
        {
            before = gate.Count;
            await Eventually(() => gate.Count >= before + 3, "three signs of life");
            return 0;
        };
        f.Start();

        await f.SendAsync("hi");
        await Eventually(() => f.State is { State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "turn done");

        Assert.Equal(TurnOutcome.Ok, f.State.LastTurn?.Outcome);
        var after = gate.Count;
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Equal(after, gate.Count);
    }

    [Fact]
    public async Task A_message_during_a_turn_is_handled_by_the_next_turn_never_two_at_once()
    {
        await using var f = await StartAsync();
        var release = new TaskCompletionSource();
        f.Host.Turn = async (inv, ct) =>
        {
            if (f.Host.Turns.Count == 1)
                await release.Task.WaitAsync(ct);
            return 0;
        };
        f.Start();

        await f.SendAsync("first");
        await Eventually(() => f.Host.Turns.Count == 1, "first turn");
        await f.SendAsync("second");
        await Task.Delay(200);
        Assert.Single(f.Host.Turns);
        release.SetResult();
        await Eventually(() => f.Host.Turns.Count == 2 && f.State is { State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "second turn done");

        Assert.Equal(1, f.Host.MaxConcurrent);
        Assert.Contains("second", Arg(f.Host.Turns.ToList()[1], 4), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Failed_turns_are_retried_with_backoff_then_the_runner_fails_and_tells_human()
    {
        await using var f = await StartAsync();
        f.Host.Turn = (_, _) => Task.FromResult(1);
        f.Start();

        await f.SendAsync("do it");
        var exit = await f.Run!.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(RunnerExit.Failed, exit);
        Assert.Equal(3, f.Host.Turns.Count);
        Assert.All(f.Host.Turns, t => Assert.Contains("do it", Arg(t, 4), StringComparison.Ordinal));
        Assert.Equal(RunnerStatus.Failed, f.State.State);
        Assert.Equal(3, f.State.ConsecutiveFailures);
        Assert.Equal("exit 1", f.State.LastError);
        var backoffs = f.Log().Where(e => (string?)e["event"] == "backoff").Select(e => (int)e["delayMs"]!).ToList();
        Assert.Equal([50, 100], backoffs);
        using var human = f.Api("human");
        var bug = Assert.Single(await human.InboxAsync(f.ProjectId, false, 50, CancellationToken.None), m => m.Type == MessageType.Bug);
        Assert.Equal("be-dev@default", bug.From);
        Assert.Contains("exit 1", bug.Body, StringComparison.Ordinal);
        Assert.Equal("failed", f.Events()[^1]);
    }

    [Fact]
    public async Task A_retry_also_carries_the_messages_that_arrived_meanwhile_directives_first()
    {
        await using var f = await StartAsync();
        f.Host.Turn = async (_, _) =>
        {
            if (f.Host.Turns.Count > 1)
                return 0;
            var res = await f.H.RunAsync("send", "be-dev", "stop everything", "--type", "directive");
            Assert.True(res.ExitCode == 0, res.Error);
            return 1;
        };
        f.Start();

        await f.SendAsync("do it");
        await Eventually(() => f.Host.Turns.Count >= 2 && f.State.State == RunnerStatus.Waiting, "retry");
        await Task.Delay(200);

        var prompt = Arg(f.Host.Turns.ToList()[1], 4);
        Assert.Contains("do it", prompt, StringComparison.Ordinal);
        Assert.Contains("stop everything", prompt, StringComparison.Ordinal);
        Assert.True(prompt.IndexOf("stop everything", StringComparison.Ordinal) < prompt.IndexOf("do it", StringComparison.Ordinal));
        Assert.Equal(2, f.Host.Turns.Count);
    }

    [Fact]
    public async Task A_success_resets_the_failure_count()
    {
        await using var f = await StartAsync();
        f.Host.Turn = (_, _) => Task.FromResult(f.Host.Turns.Count == 1 ? 1 : 0);
        f.Start();

        await f.SendAsync("do it");
        await Eventually(() => f.Host.Turns.Count == 2 && f.State.State == RunnerStatus.Waiting, "retry succeeded");

        Assert.Equal(0, f.State.ConsecutiveFailures);
        Assert.Null(f.State.LastError);
    }

    [Fact]
    public async Task An_authentication_failure_fails_the_runner_at_once()
    {
        await using var f = await StartAsync();
        f.Host.Turn = (_, _) => Task.FromResult(2);
        f.Start();

        await f.SendAsync("do it");
        var exit = await f.Run!.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(RunnerExit.Failed, exit);
        Assert.Single(f.Host.Turns);
        Assert.Equal(TurnOutcome.AuthFailed, f.State.LastTurn?.Outcome);
        using var human = f.Api("human");
        Assert.Contains(await human.InboxAsync(f.ProjectId, false, 50, CancellationToken.None),
            m => m.Type == MessageType.Bug && m.Body.Contains("auth failed", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rate_limit_still_reports_an_attach_and_directives(bool attachBeforePause)
    {
        await using var f = await StartAsync();
        f.Agent = f.Agent with { MaxTurnsPerHour = 1 };
        f.Timings = Fast with
        {
            RateWindow = TimeSpan.FromHours(1),
            AttachRefresh = TimeSpan.FromMilliseconds(50),
            AttachNotice = TimeSpan.FromMilliseconds(150),
        };
        f.Files.WriteState(Previous(f) with { TurnStarts = [DateTimeOffset.UtcNow], TurnInProgress = false, PendingMessages = [] });
        using var early = attachBeforePause ? f.Files.TryLockSession() : null;
        using var human = f.Api("human");
        var ct = TestContext.Current.CancellationToken;
        async Task<List<MessageDto>> Notices() =>
            [.. (await human.InboxAsync(f.ProjectId, false, 50, ct)).Where(m => m.Body.Contains("is attached", StringComparison.Ordinal))];
        f.Start();
        await f.SendAsync("ordinary work");
        await Eventually(() => f.State.State == RunnerStatus.Paused, "rate limited");
        using var late = attachBeforePause ? null : f.Files.TryLockSession();
        Assert.NotNull(early ?? late);
        await EventuallyAsync(async () => (await Notices()).Count == 1, "ordinary attach notice");
        await human.SendAsync(f.ProjectId, new SendMessageRequest
        {
            To = ["be-dev"], Type = MessageType.Directive, Body = "act now",
        }, ct);
        await EventuallyAsync(async () => (await Notices()).Count == 2, "directive notice");
        Assert.Single(await Notices(), m => m.Body.Contains("directive", StringComparison.Ordinal));
        (early ?? late)!.Dispose();
        Assert.Equal(RunnerStatus.Paused, f.State.State);
        Assert.Empty(f.Host.Turns);
    }

    [Fact]
    public async Task Max_turns_per_hour_pauses_tells_human_once_and_resumes()
    {
        await using var f = await StartAsync();
        f.Agent = f.Agent with { MaxTurnsPerHour = 1 };
        f.Start();

        await f.SendAsync("one");
        await Eventually(() => f.Host.Turns.Count == 1, "first turn");
        await f.SendAsync("two");
        await Eventually(() => f.Files.ReadState()?.State == RunnerStatus.Paused, "paused");
        Assert.Single(f.Host.Turns);
        await Eventually(() => f.Host.Turns.Count == 2, "resumed turn");

        Assert.Contains("two", Arg(f.Host.Turns.ToList()[1], 4), StringComparison.Ordinal);
        Assert.Contains("paused", f.Events());
        Assert.Contains("resumed", f.Events());
        using var human = f.Api("human");
        var told = (await human.InboxAsync(f.ProjectId, false, 50, CancellationToken.None)).Where(m => m.Body.Contains("paused", StringComparison.Ordinal)).ToList();
        Assert.Single(told);
    }

    [Fact]
    public async Task A_turn_past_its_timeout_is_stopped_and_counts_as_a_failure()
    {
        await using var f = await StartAsync();
        f.Agent = f.Agent with { TurnTimeoutMinutes = 1 };
        f.Host.Turn = async (_, ct) =>
        {
            if (f.Host.Turns.Count == 1)
                await Task.Delay(Timeout.Infinite, ct);
            return 0;
        };
        f.Start();

        await f.SendAsync("slow");
        await Eventually(() => f.Host.Turns.Count == 2 && f.State.State == RunnerStatus.Waiting, "retry after timeout");

        var ends = f.Log().Where(e => (string?)e["event"] == "turn_end").ToList();
        Assert.Equal("timeout", (string?)ends[0]["outcome"]);
        Assert.Contains("backoff", f.Events());
    }

    [Fact]
    public async Task The_turn_clock_is_paused_while_a_permission_question_waits_for_human()
    {
        await using var f = await StartAsync();
        f.Agent = f.Agent with { TurnTimeoutMinutes = 1 };
        var question = await f.QuestionAsync();
        f.Host.Turn = async (_, ct) =>
        {
            // 600 ms waiting for human (3x the 200 ms turn timeout), then 50 ms of work.
            f.Files.WritePermission(new PendingPermission(question.Id, "Bash", DateTimeOffset.UtcNow));
            await Task.Delay(600, ct);
            f.Files.ClearPermission();
            await Task.Delay(50, ct);
            return 0;
        };
        f.Start();

        await f.SendAsync("needs a permission");
        await Eventually(() => f.State is { State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "turn done");

        Assert.Equal(TurnOutcome.Ok, f.State.LastTurn!.Outcome);
        Assert.Single(f.Host.Turns);
    }

    static CreatePermissionRequest DelegatedRequest => new() { Tool = "Bash", Request = "make", Route = PermissionRoute.Human, Reason = "test" };

    [Fact]
    public async Task An_open_delegated_request_pauses_the_turn_clock()
    {
        await using var f = await StartAsync();
        f.Agent = f.Agent with { TurnTimeoutMinutes = 1, Delegation = new() { Lead = true } };
        f.Host.Turn = async (_, ct) =>
        {
            using var agent = f.Api("be-dev");
            var p = await agent.CreatePermissionAsync(f.ProjectId, DelegatedRequest, ct);
            f.Files.WritePermission(new PendingPermission(null, "Bash", DateTimeOffset.UtcNow, PermissionId: p.Id, Phase: "lead"));
            await Task.Delay(600, ct);
            f.Files.ClearPermission();
            await Task.Delay(50, ct);
            return 0;
        };
        f.Start();

        await f.SendAsync("needs a permission");
        await Eventually(() => f.State is { State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "turn done");

        Assert.Equal(TurnOutcome.Ok, f.State.LastTurn!.Outcome);
    }

    [Fact]
    public async Task A_forged_delegated_request_does_not_pause_the_turn_clock()
    {
        await using var f = await StartAsync();
        f.Agent = f.Agent with { TurnTimeoutMinutes = 1, Delegation = new() { Lead = true } };
        f.Host.Turn = async (_, ct) =>
        {
            f.Files.WritePermission(new PendingPermission(null, "Bash", DateTimeOffset.UtcNow, PermissionId: "01FORGED", Phase: "lead"));
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        };
        f.Start();

        await f.SendAsync("work");
        await Eventually(() => f.State is { LastTurn.Outcome: TurnOutcome.Timeout }, "timed out");
    }

    [Fact]
    public async Task A_delegated_request_left_open_by_the_turn_is_cancelled_with_one_notice()
    {
        await using var f = await StartAsync();
        f.Agent = f.Agent with { Delegation = new() { Lead = true } };
        PermissionDto? p = null;
        f.Host.Turn = async (_, ct) =>
        {
            using var agent = f.Api("be-dev");
            p = await agent.CreatePermissionAsync(f.ProjectId, DelegatedRequest, ct);
            f.Files.WritePermission(new PendingPermission(p.QuestionId, "Bash", DateTimeOffset.UtcNow, PermissionId: p.Id, Phase: "human"));
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        };
        f.Start();
        await f.SendAsync("work");
        await Eventually(() => f.Files.TryReadPermission() is not null, "request open");

        f.Files.RequestInterrupt(new InterruptRequest("attach", DateTimeOffset.UtcNow));
        await Eventually(() => f.State is { State: RunnerStatus.Waiting, LastTurn.Outcome: TurnOutcome.Interrupted }, "interrupted");

        Assert.Null(f.Files.ReadPermission());
        using var human = f.Api("human");
        Assert.Equal(PermissionState.Denied, (await human.PermissionAsync(f.ProjectId, p!.Id, CancellationToken.None)).State);
        Assert.Single(await human.ThreadAsync(f.ProjectId, "perm-be-dev", CancellationToken.None), m => m.Type == MessageType.Status);
    }

    [Fact]
    public async Task A_permission_file_forged_by_the_agent_does_not_pause_the_turn_clock()
    {
        // T-10 bug: the agent can write permission.json itself ($AGENT_TEAM_RUNNER_DIR); only permit's real questions pause.
        await using var f = await StartAsync();
        f.Agent = f.Agent with { TurnTimeoutMinutes = 1 };
        f.Host.Turn = async (_, ct) =>
        {
            f.Files.WritePermission(new PendingPermission("01FORGED0000000000000000000", "Bash", DateTimeOffset.UtcNow));
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        };
        f.Start();

        await f.SendAsync("work");
        await Eventually(() => f.State is { LastTurn.Outcome: TurnOutcome.Timeout }, "timed out");

        using var human = f.Api("human");
        var thread = await human.ThreadAsync(f.ProjectId, "perm-be-dev", CancellationToken.None);
        Assert.DoesNotContain(thread, m => m.Body.Contains("01FORGED", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_expired_question_does_not_pause_the_turn_clock_and_is_announced_at_turn_end()
    {
        // T-14 (review 12): permit denied on timeout but could not send the notice before it exited.
        await using var f = await StartAsync();
        f.Agent = f.Agent with { TurnTimeoutMinutes = 1 };
        var question = await f.QuestionAsync();
        f.Host.Turn = async (_, ct) =>
        {
            f.Files.WritePermission(new PendingPermission(null, null, null, Expired: [question.Id]));
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        };
        f.Start();

        await f.SendAsync("work");
        await Eventually(() => f.State is { State: RunnerStatus.Waiting, LastTurn.Outcome: TurnOutcome.Timeout }, "timed out");

        Assert.Null(f.Files.ReadPermission());
        Assert.Contains("permission_expired", f.Events());
        using var human = f.Api("human");
        var thread = await human.ThreadAsync(f.ProjectId, "perm-be-dev", CancellationToken.None);
        Assert.Equal(question.Id, Assert.Single(thread, m => m.Type == MessageType.Status).ReplyTo);
    }

    [Fact]
    public async Task At_turn_end_every_expired_question_and_the_pending_one_are_announced()
    {
        // pr-t14 review 2: permit timed out on q1 without sending its notice, then asked q2 and was killed with the CLI.
        await using var f = await StartAsync();
        var q1 = await f.QuestionAsync();
        var q2 = await f.QuestionAsync();
        f.Host.Turn = async (_, ct) =>
        {
            f.Files.WritePermission(new PendingPermission(q2.Id, "Bash", DateTimeOffset.UtcNow, Expired: [q1.Id]));
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        };
        f.Start();
        await f.SendAsync("work");
        await Eventually(() => f.Host.Turns.Count == 1, "turn");

        f.Files.RequestInterrupt(new InterruptRequest("attach", DateTimeOffset.UtcNow));
        await Eventually(() => f.State is { State: RunnerStatus.Waiting, LastTurn.Outcome: TurnOutcome.Interrupted }, "interrupted");

        Assert.Null(f.Files.ReadPermission());
        using var human = f.Api("human");
        var notices = (await human.ThreadAsync(f.ProjectId, "perm-be-dev", CancellationToken.None)).Where(m => m.Type == MessageType.Status).ToList();
        Assert.Equal([q1.Id, q2.Id], notices.Select(m => m.ReplyTo).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task The_pause_for_one_question_lasts_at_most_its_permission_timeout()
    {
        // permit gives up after permissionTimeoutMinutes: a permission.json left behind (permit died, the CLI went on)
        // pauses the clock for that long plus one unit at most.
        await using var f = await StartAsync();
        f.Timings = Fast with { PermissionTimeoutUnit = TimeSpan.FromMilliseconds(200) };
        f.Agent = f.Agent with { TurnTimeoutMinutes = 1, PermissionTimeoutMinutes = 1 };
        var question = await f.QuestionAsync();
        var started = DateTime.UtcNow;
        f.Host.Turn = async (_, ct) =>
        {
            f.Files.WritePermission(new PendingPermission(question.Id, "Bash", DateTimeOffset.UtcNow));
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        };
        f.Start();

        await f.SendAsync("work");
        await Eventually(() => f.State is { LastTurn.Outcome: TurnOutcome.Timeout }, "timed out");

        // 200 ms of work + at most 400 ms of pause (1 + 1 units of 200 ms).
        Assert.True(DateTime.UtcNow - started >= TimeSpan.FromMilliseconds(550), "the real question did not pause the clock");
    }

    [Fact]
    public async Task The_pause_in_one_turn_lasts_at_most_twice_the_permission_timeout()
    {
        // Architect (T-10 follow-up): one question after another pauses the clock at most 2 x permissionTimeoutMinutes per turn.
        await using var f = await StartAsync();
        f.Timings = Fast with { PermissionTimeoutUnit = TimeSpan.FromMilliseconds(300) };
        f.Agent = f.Agent with { TurnTimeoutMinutes = 1, PermissionTimeoutMinutes = 2 };
        // T-20: six questions, so the turn without a per-turn cap (≥ 5 s) is far from the bound (3.2 s) and the bound far
        // from the expected ~1.4 s.
        var questions = new List<MessageDto>();
        for (var i = 0; i < 6; i++)
        {
            questions.Add(await f.QuestionAsync());
        }
        var started = DateTime.UtcNow;
        f.Host.Turn = async (_, ct) =>
        {
            // Each question waits 800 ms (inside its own 900 ms cap); without a per-turn cap the turn would last ~5 s.
            foreach (var question in questions)
            {
                f.Files.WritePermission(new PendingPermission(question.Id, "Bash", DateTimeOffset.UtcNow));
                await Task.Delay(TimeSpan.FromMilliseconds(800), ct);
            }
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        };
        f.Start();

        await f.SendAsync("work");
        await Eventually(() => f.State is { LastTurn.Outcome: TurnOutcome.Timeout }, "timed out");

        // 200 ms of work + at most 1.2 s of pause (2 x 2 units of 300 ms).
        var elapsed = DateTime.UtcNow - started;
        Assert.True(elapsed < TimeSpan.FromMilliseconds(3200), $"paused beyond the per-turn cap: {elapsed} (uncapped ≥ 5 s)");
        Assert.True(elapsed >= TimeSpan.FromMilliseconds(1300), $"the questions did not pause the clock: {elapsed}");
    }

    [Fact]
    public async Task The_answer_to_a_permit_question_is_acked_without_a_turn()
    {
        // T-8 QA (architect decision): permit has already consumed the answer; a turn on it only confuses the agent.
        await using var f = await StartAsync();
        var question = await f.QuestionAsync();
        f.Start();
        await Eventually(() => f.Files.ReadState()?.State == RunnerStatus.Waiting, "waiting");

        var answer = await f.AnswerAsync(question.Id, "yes-permit-answer");
        await Eventually(() => f.Events().Contains("permission_answer"), "answer acked");
        await f.SendAsync("real work");
        await Eventually(() => f.Host.Turns.Count == 1 && f.State is { State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "turn done");

        Assert.Single(f.Host.Turns);
        Assert.DoesNotContain("yes-permit-answer", Arg(f.Host.Turns.Single(), 4), StringComparison.Ordinal);
        Assert.Contains("real work", Arg(f.Host.Turns.Single(), 4), StringComparison.Ordinal);
        using var agent = f.Api("be-dev");
        Assert.DoesNotContain(await agent.InboxAsync(f.ProjectId, true, 100, CancellationToken.None), m => m.Id == answer.Id);
    }

    /// <summary>Records the paths the runner's API client requests.</summary>
    sealed class Recorder : DelegatingHandler
    {
        public ConcurrentQueue<string> Paths { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Paths.Enqueue(request.Method + " " + request.RequestUri!.AbsolutePath);
            return base.SendAsync(request, ct);
        }
    }

    [Fact]
    public async Task Checking_a_permit_question_reads_that_message_not_the_whole_thread()
    {
        // T-14 (review 9): perm-<agent> grows with every permission ever asked.
        await using var f = await StartAsync();
        var recorder = new Recorder { InnerHandler = f.H.Environment().HttpHandler! };
        f.Connect = _ => Task.FromResult(TeamApiClient.Create(f.H.Environment() with { HttpHandler = recorder }, Server,
            new CredentialStore(f.H.Dirs.DataDir).Get(f.ProjectId, "be-dev")));
        var question = await f.QuestionAsync();
        f.Start();
        await Eventually(() => f.Files.ReadState()?.State == RunnerStatus.Waiting, "waiting");

        await f.AnswerAsync(question.Id, "yes-permit-answer");
        await Eventually(() => f.Events().Contains("permission_answer"), "answer acked");

        Assert.DoesNotContain(recorder.Paths, p => p.Contains("/threads/", StringComparison.Ordinal));
        Assert.Contains(recorder.Paths, p => p == $"GET /api/v2/projects/{f.ProjectId}/messages/{question.Id}");
    }

    [Fact]
    public async Task Another_agents_answer_in_the_permission_thread_runs_a_turn()
    {
        // Architect: only human answers permit; an agent's answer there is a normal message for the agent.
        await using var f = await StartAsync();
        await f.H.JoinAsync("tester");
        using var agent = f.Api("be-dev");
        var question = await agent.SendAsync(f.ProjectId, new SendMessageRequest
        {
            To = ["human", "tester"], Type = MessageType.Question, Thread = "perm-be-dev",
            Body = "Permission request from be-dev (fake): Bash rm x in /w. Answer yes or no.",
        }, CancellationToken.None);
        f.Start();
        await Eventually(() => f.Files.ReadState()?.State == RunnerStatus.Waiting, "waiting");

        await f.AnswerAsync(question.Id, "an-answer-from-tester", from: "tester");
        await Eventually(() => f.Host.Turns.Count == 1, "turn");

        Assert.Contains("an-answer-from-tester", Arg(f.Host.Turns.Single(), 4), StringComparison.Ordinal);
        Assert.DoesNotContain("permission_answer", f.Events());
    }

    [Fact]
    public async Task An_answer_to_a_question_outside_the_permission_thread_runs_a_turn()
    {
        await using var f = await StartAsync();
        f.Start();
        await Eventually(() => f.Files.ReadState()?.State == RunnerStatus.Waiting, "waiting");

        // The agent's own question to human in a work thread: the answer is for the agent, not for permit.
        using var agent = f.Api("be-dev");
        var question = await agent.SendAsync(f.ProjectId, new SendMessageRequest
        {
            To = ["human"], Type = MessageType.Question, Thread = "design", Body = "which db?",
        }, CancellationToken.None);
        await f.AnswerAsync(question.Id, "an-answer-to-something-else", thread: "design");
        await Eventually(() => f.Host.Turns.Count == 1, "turn");

        Assert.Contains("an-answer-to-something-else", Arg(f.Host.Turns.Single(), 4), StringComparison.Ordinal);
        Assert.DoesNotContain("permission_answer", f.Events());
    }

    [Fact]
    public async Task After_a_normal_turn_end_what_is_left_in_its_group_is_killed_and_logged()
    {
        // T-14 (review 11): background children of a finished turn kept ports and piled up.
        await using var f = await StartAsync();
        f.Host.LeftInGroup = 2;
        f.Start();

        await f.SendAsync("work");
        await Eventually(() => f.State is { State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "turn done");

        Assert.Equal(FakeHost.Started, Assert.Single(f.Host.Ended));
        var killed = Assert.Single(f.Log(), e => (string?)e["event"] == "turn_children_killed");
        Assert.Equal(2, (int)killed["count"]!);
        Assert.Equal(1, (int)killed["turn"]!);
    }

    [Fact]
    public async Task A_turn_that_left_nothing_logs_no_children_killed()
    {
        await using var f = await StartAsync();
        f.Start();

        await f.SendAsync("work");
        await Eventually(() => f.State is { State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "turn done");

        Assert.Single(f.Host.Ended);
        Assert.DoesNotContain("turn_children_killed", f.Events());
    }

    [Fact]
    public async Task A_turn_records_its_CLI_process_in_the_state_until_it_ends()
    {
        // PR #14 item 4: a runner killed mid-turn leaves the CLI running; the next start must find it.
        await using var f = await StartAsync();
        CliProcess? during = null;
        f.Host.Turn = (_, _) =>
        {
            during = f.State.CliProcess;
            return Task.FromResult(0);
        };
        f.Start();

        await f.SendAsync("work");
        await Eventually(() => f.State is { State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "turn done");

        Assert.Equal(FakeHost.Started, during);
        Assert.Null(f.State.CliProcess);
    }

    void WriteOrphanState(Fixture f, CliProcess orphan) => f.Files.WriteState(new RunnerState
    {
        Agent = "be-dev", ProjectId = f.ProjectId, Cli = "fake", Pid = 1, State = RunnerStatus.Running,
        Since = DateTimeOffset.UtcNow, SessionId = "5f0c2f4e-0000-4000-8000-000000000001", SessionCreated = true,
        CliProcess = orphan,
    });

    [Fact]
    public async Task On_start_a_CLI_left_running_by_a_killed_runner_is_stopped_and_logged()
    {
        await using var f = await StartAsync();
        var orphan = new CliProcess(777, DateTimeOffset.UtcNow.AddMinutes(-3));
        WriteOrphanState(f, orphan);
        f.Host.Alive[orphan] = true;
        f.Start();

        await Eventually(() => f.State.State == RunnerStatus.Waiting, "waiting");

        Assert.Equal([orphan], f.Host.Killed);
        var killed = Assert.Single(f.Log(), e => (string?)e["event"] == "orphan_cli_killed");
        Assert.Equal(777, (int)killed["pid"]!);
        Assert.Null(f.State.CliProcess);
    }

    [Fact]
    public async Task The_orphan_stays_in_the_state_until_its_cleanup_is_over()
    {
        // PR #14 second review (item 4): a runner killed during the cleanup must leave the orphan's identity behind.
        await using var f = await StartAsync();
        var orphan = new CliProcess(777, DateTimeOffset.UtcNow.AddMinutes(-3));
        WriteOrphanState(f, orphan);
        f.Host.Alive[orphan] = true;
        var release = new TaskCompletionSource();
        f.Host.KillDelay = release.Task;
        f.Start();

        await Eventually(() => !f.Host.Killed.IsEmpty, "cleanup started");
        await Task.Delay(100);
        Assert.Equal(orphan, f.State.CliProcess);
        release.SetResult();

        await Eventually(() => f.State.State == RunnerStatus.Waiting, "waiting");
        Assert.Null(f.State.CliProcess);
    }

    [Fact]
    public async Task On_start_a_CLI_that_already_ended_is_left_alone()
    {
        await using var f = await StartAsync();
        WriteOrphanState(f, new CliProcess(777, DateTimeOffset.UtcNow.AddMinutes(-3)));
        f.Start();

        await Eventually(() => f.State.State == RunnerStatus.Waiting, "waiting");

        Assert.Empty(f.Host.Killed);
        Assert.DoesNotContain("orphan_cli_killed", f.Events());
    }

    [Fact]
    public async Task A_question_still_pending_when_the_turn_ends_is_closed_for_human()
    {
        await using var f = await StartAsync();
        using var agent = f.Api("be-dev");
        var question = await agent.SendAsync(f.ProjectId, new SendMessageRequest
        {
            To = ["human"], Type = MessageType.Question, Thread = "perm-be-dev", Body = "Permission request from be-dev (fake): Bash rm x in /w. Answer yes or no.",
        }, CancellationToken.None);
        f.Host.Turn = async (_, ct) =>
        {
            // permit is killed with the CLI: its question stays pending.
            f.Files.WritePermission(new PendingPermission(question.Id, "Bash", DateTimeOffset.UtcNow));
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        };
        f.Start();
        await f.SendAsync("work");
        await Eventually(() => f.Host.Turns.Count == 1, "turn");

        f.Files.RequestInterrupt(new InterruptRequest("attach", DateTimeOffset.UtcNow));
        await Eventually(() => f.State is { State: RunnerStatus.Waiting, LastTurn.Outcome: TurnOutcome.Interrupted }, "interrupted");

        Assert.Null(f.Files.ReadPermission());
        Assert.Contains("permission_expired", f.Events());
        using var human = f.Api("human");
        var thread = await human.ThreadAsync(f.ProjectId, "perm-be-dev", CancellationToken.None);
        var expired = Assert.Single(thread, m => m.Type == MessageType.Status);
        Assert.Equal($"permission question {question.Id} expired: denied", expired.Body);
        Assert.Equal(question.Id, expired.ReplyTo);
    }

    [Fact]
    public async Task A_stop_request_while_waiting_stops_without_waiting_out_the_long_poll()
    {
        await using var f = await StartAsync();
        f.Timings = Fast with { WaitPerCall = TimeSpan.FromSeconds(30) };
        f.Start();
        await Eventually(() => f.Files.ReadState()?.State == RunnerStatus.Waiting, "waiting");
        await Task.Delay(100);

        var started = DateTime.UtcNow;
        Assert.Equal(RunnerExit.Stopped, await f.StopAsync());

        // Not at the end of the 30 s long-poll (T-20: bound 5 s, was 2 s).
        var elapsed = DateTime.UtcNow - started;
        Assert.True(elapsed < TimeSpan.FromSeconds(5), $"stopped {elapsed} after the request (long-poll 30 s)");
        Assert.Equal(RunnerStatus.Stopped, f.State.State);
        Assert.False(File.Exists(f.Files.StopPath));
        Assert.Equal(["stopping", "stopped"], f.Events()[^2..]);
    }

    [Fact]
    public async Task A_stop_request_during_a_turn_stops_after_it()
    {
        await using var f = await StartAsync();
        var release = new TaskCompletionSource();
        f.Host.Turn = async (_, ct) =>
        {
            await release.Task.WaitAsync(ct);
            return 0;
        };
        f.Start();
        await f.SendAsync("work");
        await Eventually(() => f.Host.Turns.Count == 1, "turn");

        f.Files.RequestStop(new StopRequest(false, DateTimeOffset.UtcNow));
        await Task.Delay(200);
        Assert.False(f.Run!.IsCompleted);
        release.SetResult();

        Assert.Equal(RunnerExit.Stopped, await f.Run.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(TurnOutcome.Ok, f.State.LastTurn?.Outcome);
    }

    [Fact]
    public async Task Stop_now_interrupts_the_turn()
    {
        await using var f = await StartAsync();
        f.Host.Turn = async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        };
        f.Start();
        await f.SendAsync("work");
        await Eventually(() => f.Host.Turns.Count == 1, "turn");

        Assert.Equal(RunnerExit.Stopped, await f.StopAsync(now: true));

        Assert.Equal(TurnOutcome.Interrupted, f.State.LastTurn?.Outcome);
        Assert.Equal(0, f.State.ConsecutiveFailures);
    }

    [Fact]
    public async Task An_interrupt_request_cancels_the_turn_without_backoff_and_the_runner_keeps_waiting()
    {
        await using var f = await StartAsync();
        f.Host.Turn = async (_, ct) =>
        {
            if (f.Host.Turns.Count == 1)
                await Task.Delay(Timeout.Infinite, ct);
            return 0;
        };
        f.Start();
        await f.SendAsync("work");
        await Eventually(() => f.Host.Turns.Count == 1, "turn");

        f.Files.RequestInterrupt(new InterruptRequest("attach", DateTimeOffset.UtcNow));
        await Eventually(() => f.State is { State: RunnerStatus.Waiting, LastTurn.Outcome: TurnOutcome.Interrupted }, "interrupted");

        Assert.Null(f.Files.ReadInterrupt());
        Assert.Equal(0, f.State.ConsecutiveFailures);
        Assert.DoesNotContain("backoff", f.Events());
        Assert.Single(f.Host.Turns);
        await f.SendAsync("again");
        await Eventually(() => f.Host.Turns.Count == 2, "next turn");
    }

    [Fact]
    public async Task After_an_interrupt_the_runner_leaves_the_session_to_attach_even_with_messages_queued()
    {
        await using var f = await StartAsync();
        f.Timings = Fast with { AttachYield = TimeSpan.FromSeconds(10) };
        f.Host.Turn = async (_, ct) =>
        {
            if (f.Host.Turns.Count == 1)
                await Task.Delay(Timeout.Infinite, ct);
            return 0;
        };
        f.Start();
        await f.SendAsync("work");
        await Eventually(() => f.Host.Turns.Count == 1, "turn");
        await f.SendAsync("queued while the turn runs");

        // attach --now: asks for the interrupt, then polls for the lock more slowly than the runner does.
        f.Files.RequestInterrupt(new InterruptRequest("attach", DateTimeOffset.UtcNow));
        FileLock? attached = null;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (attached is null && DateTime.UtcNow < deadline)
        {
            await Task.Delay(200);
            attached = f.Files.TryLockSession();
        }

        Assert.NotNull(attached);
        await Task.Delay(200);
        Assert.Single(f.Host.Turns);
        attached.Dispose();
        await Eventually(() => f.Host.Turns.Count == 2, "turn after attach left");
        Assert.Contains("queued while the turn runs", Arg(f.Host.Turns.ToList()[1], 4), StringComparison.Ordinal);
    }

    [Fact]
    public async Task After_an_interrupt_nobody_takes_the_runner_waits_at_most_attach_yield()
    {
        await using var f = await StartAsync();
        f.Host.Turn = async (_, ct) =>
        {
            if (f.Host.Turns.Count == 1)
                await Task.Delay(Timeout.Infinite, ct);
            return 0;
        };
        f.Start();
        await f.SendAsync("work");
        await Eventually(() => f.Host.Turns.Count == 1, "turn");
        await f.SendAsync("queued");

        f.Files.RequestInterrupt(new InterruptRequest("attach", DateTimeOffset.UtcNow));
        await Eventually(() => f.State.LastTurn?.Outcome == TurnOutcome.Interrupted, "interrupted");
        var interrupted = DateTime.UtcNow;
        await Eventually(() => f.Host.Turns.Count == 2, "next turn after the yield");

        Assert.True(DateTime.UtcNow - interrupted >= TimeSpan.FromMilliseconds(250), "the runner did not yield to attach");
        Assert.Contains("attach_yield", f.Events());
    }

    [Fact]
    public async Task A_stale_interrupt_request_is_deleted_without_effect()
    {
        await using var f = await StartAsync();
        f.Files.EnsureDirectory();
        f.Files.RequestInterrupt(new InterruptRequest("attach", DateTimeOffset.UtcNow));
        f.Start();
        await Eventually(() => f.Files.ReadInterrupt() is null && f.Files.ReadState()?.State == RunnerStatus.Waiting, "stale interrupt removed");

        await f.SendAsync("work");
        await Eventually(() => f.State.LastTurn?.Outcome == TurnOutcome.Ok, "turn ok");
    }

    [Fact]
    public async Task After_a_crash_during_a_turn_unacknowledged_messages_go_to_one_recovery_turn()
    {
        await using var f = await StartAsync();
        await f.SendAsync("handled before the crash");
        await f.SendAsync("not yet handled");
        using (var agent = f.Api("be-dev"))
        {
            var inbox = await agent.InboxAsync(f.ProjectId, true, 50, CancellationToken.None);
            await agent.AckAsync(f.ProjectId, [inbox.Single(m => m.Body == "handled before the crash").Id], CancellationToken.None);
        }
        f.Files.EnsureDirectory();
        f.Files.WriteState(new RunnerState
        {
            Agent = "be-dev", ProjectId = f.ProjectId, Cli = "fake", Pid = 1, State = RunnerStatus.Running,
            Since = DateTimeOffset.UtcNow, SessionId = "5f0c2f4e-0000-4000-8000-000000000001", SessionCreated = true, TurnInProgress = true,
        });
        f.Start();

        await Eventually(() => f.Host.Turns.Count == 1 && f.State is { State: RunnerStatus.Waiting, TurnInProgress: false }, "recovery turn");
        await Task.Delay(200);

        var turn = Assert.Single(f.Host.Turns);
        Assert.Equal(["turn", "--resume", "5f0c2f4e-0000-4000-8000-000000000001"], turn.Arguments.Take(3));
        Assert.StartsWith(Prompts.RecoveryLine, Arg(turn, 4), StringComparison.Ordinal);
        Assert.Contains("not yet handled", Arg(turn, 4), StringComparison.Ordinal);
        Assert.DoesNotContain("handled before the crash", Arg(turn, 4), StringComparison.Ordinal);
    }

    sealed class TimeoutFirstNotice(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public int Attempts;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.EndsWith("/messages", StringComparison.Ordinal)
                && Interlocked.Increment(ref Attempts) == 1)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            return await base.SendAsync(request, ct);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rotation_tracks_work_retries_a_timed_out_notice_and_resumes_after_detach(bool manual)
    {
        await using var f = await StartAsync();
        f.Agent = f.Agent with { NewSession = manual, RotateAbove = 100 };
        f.Files.WriteState(Previous(f) with { ContextTokens = 101 });
        f.Timings = Fast with { AttachRefresh = TimeSpan.FromMilliseconds(50) };
        using var attach = f.Files.TryLockSession()!;
        using var gate = new TimeoutFirstNotice(f.H.Handler);
        var token = new CredentialStore(f.H.Dirs.DataDir).Get(f.ProjectId, "be-dev");
        f.Connect = _ => Task.FromResult(TeamApiClient.Create(f.H.Environment() with { HttpHandler = gate }, Server, token));
        var question = await f.QuestionAsync();
        await f.AnswerAsync(question.Id, "yes");
        using var human = f.Api("human");
        var ct = TestContext.Current.CancellationToken;
        var directive = await human.SendAsync(f.ProjectId, new SendMessageRequest
        {
            To = ["be-dev"], Type = MessageType.Directive, Body = "resume this",
        }, ct);
        f.Start();
        await EventuallyAsync(async () => (await human.InboxAsync(f.ProjectId, false, 50, ct))
            .Any(m => m.Thread == "runner-be-dev" && m.Body.Contains("1 message waiting", StringComparison.Ordinal)), "retried notice");
        Assert.Equal(2, gate.Attempts);
        Assert.Equal([directive.Id], f.State.PendingMessages);
        Assert.Empty(f.Host.Turns);
        attach.Dispose();
        await Eventually(() => !f.Host.Turns.IsEmpty && f.State.PendingMessages.Count == 0, "work after rotation");
        Assert.Contains("resume this", Arg(Assert.Single(f.Host.Turns), 4));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rotation_without_attach_starts_no_turn_for_an_old_unacked_message(bool manual)
    {
        await using var f = await StartAsync();
        await f.SendAsync("old, handled by a turn, never acked");
        await DeliverAsync(f); // delivered in an earlier runner's life, no longer pending
        f.Agent = f.Agent with { NewSession = manual, RotateAbove = 100 };
        f.Files.WriteState(Previous(f) with { ContextTokens = 101 });
        f.Start();
        await Eventually(() => f.Events().Contains("session_reset"), "rotated");
        await Eventually(() => f.Events().Contains("waiting"), "waiting after rotation");
        Assert.Empty(f.Host.Turns);
        Assert.Empty(f.State.PendingMessages);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rotation_recovers_a_message_read_by_attach_after_the_last_poll(bool manual)
    {
        await using var f = await StartAsync(1000);
        f.Agent = f.Agent with { NewSession = manual, RotateAbove = 100 };
        f.Files.WriteState(Previous(f) with { ContextTokens = 101, TurnInProgress = false, PendingMessages = [] });
        f.Timings = Fast with { AttachRefresh = TimeSpan.FromMinutes(5) }; // the detach comes before the next refresh
        using var attach = f.Files.TryLockSession()!;
        f.Start();
        await Eventually(() => f.Events().Contains("attach_wait"), "attached");
        await f.SendAsync("late-work");
        {
            using var agent = f.Api("be-dev"); // the attached session looks at its inbox and does not acknowledge
            Assert.Single(await agent.InboxAsync(f.ProjectId, true, 100, TestContext.Current.CancellationToken));
        }
        attach.Dispose();

        await Eventually(() => f.Host.Turns.Any(t => Arg(t, 4).Contains("late-work", StringComparison.Ordinal)), "a turn with the late message");
    }

    [Theory]
    [InlineData(true, null, true)]
    [InlineData(false, 101L, true)]
    [InlineData(false, 100L, false)]
    [InlineData(false, null, false)]
    public async Task Rotation_waits_for_attach_and_preserves_turn_window(bool manual, long? context, bool rotate)
    {
        await using var f = await StartAsync();
        f.Agent = f.Agent with { NewSession = manual, RotateAbove = 100 };
        var old = Previous(f) with { ContextTokens = context, TurnStarts = [DateTimeOffset.UtcNow] };
        f.Files.WriteState(old);
        using var attach = f.Files.TryLockSession()!;
        f.Start();
        await Eventually(() => f.State.Pid != old.Pid, "runner started");
        Assert.Equal(old.SessionId, f.State.SessionId);
        attach.Dispose();
        await Eventually(() => f.State.State == RunnerStatus.Waiting, "waiting");
        Assert.Equal(rotate, old.SessionId != f.State.SessionId);
        Assert.Equal(!rotate, f.State.SessionCreated);
        Assert.Single(f.State.TurnStarts);
        Assert.Empty(f.Host.Turns);
    }

    RunnerState Previous(Fixture f, string cli = "fake", bool turnInProgress = false, IReadOnlyList<string>? pending = null) => new()
    {
        Agent = "be-dev", ProjectId = f.ProjectId, Cli = cli, Pid = 1, State = RunnerStatus.Stopped,
        Since = DateTimeOffset.UtcNow, SessionId = "5f0c2f4e-0000-4000-8000-000000000001", SessionCreated = true,
        TurnInProgress = turnInProgress, PendingMessages = pending ?? [],
    };

    /// <summary>Long-polls be-dev's inbox as a runner would, so the messages count as delivered.</summary>
    static async Task DeliverAsync(Fixture f)
    {
        using var agent = f.Api("be-dev");
        while (await agent.WaitAsync(f.ProjectId, 1, CancellationToken.None) is { Count: > 0 })
        {
        }
    }

    [Fact]
    public async Task A_cli_change_starts_a_new_session()
    {
        // PR #14 item 12: the other CLI has no such session; resuming it would fail every turn.
        await using var f = await StartAsync();
        f.Files.EnsureDirectory();
        f.Files.WriteState(Previous(f, cli: "claude"));
        f.Start();

        await Eventually(() => f.Files.ReadState()?.State == RunnerStatus.Waiting, "waiting");

        Assert.NotEqual("5f0c2f4e-0000-4000-8000-000000000001", f.State.SessionId);
        Assert.True(Guid.TryParse(f.State.SessionId, out _));
        Assert.False(f.State.SessionCreated);
        var reset = Assert.Single(f.Log(), e => (string?)e["event"] == "session_reset");
        Assert.Equal("claude", (string?)reset["from"]);
        Assert.Equal("fake", (string?)reset["to"]);
    }

    [Fact]
    public async Task A_batch_is_pending_in_the_state_from_delivery_until_its_turn_succeeds()
    {
        // PR #14 item 13.
        await using var f = await StartAsync();
        IReadOnlyList<string>? during = null;
        f.Host.Turn = (_, _) =>
        {
            during = f.State.PendingMessages;
            return Task.FromResult(0);
        };
        f.Start();

        await f.SendAsync("work");
        await Eventually(() => f.State is { State: RunnerStatus.Waiting, LastTurn.Outcome: TurnOutcome.Ok }, "turn ok");

        Assert.Single(during!);
        Assert.Empty(f.State.PendingMessages);
    }

    [Fact]
    public async Task A_delivered_batch_left_unfinished_is_recovered_at_the_next_start_without_turnInProgress()
    {
        // PR #14 item 13: retries exhausted, or a stop while paused or waiting for attach, leave turnInProgress false.
        await using var f = await StartAsync();
        await f.SendAsync("delivered but never done");
        await DeliverAsync(f);
        string id;
        using (var agent = f.Api("be-dev"))
        {
            id = Assert.Single(await agent.InboxAsync(f.ProjectId, true, 50, CancellationToken.None)).Id;
        }
        f.Files.EnsureDirectory();
        f.Files.WriteState(Previous(f, pending: [id]));
        f.Start();

        await Eventually(() => f.Host.Turns.Count == 1, "recovery turn");

        Assert.StartsWith(Prompts.RecoveryLine, Arg(f.Host.Turns.Single(), 4), StringComparison.Ordinal);
        Assert.Contains("delivered but never done", Arg(f.Host.Turns.Single(), 4), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_recovery_batch_is_pending_before_its_turn_so_a_stop_meanwhile_keeps_it()
    {
        // PR #14 second review (item 5): recovery reads mark the messages delivered; a stop while waiting for the
        // session lock clears turnInProgress, so only pendingMessages can bring them back.
        await using var f = await StartAsync();
        await f.SendAsync("recover me");
        await DeliverAsync(f);
        f.Files.EnsureDirectory();
        f.Files.WriteState(Previous(f, turnInProgress: true));
        using var attach = f.Files.TryLockSession();
        f.Start();

        await Eventually(() => f.Events().Contains("attach_wait"), "recovery waits for the session lock");
        Assert.Equal(RunnerExit.Stopped, await f.StopAsync());

        Assert.Empty(f.Host.Turns);
        Assert.False(f.State.TurnInProgress);
        Assert.Single(f.State.PendingMessages);
    }

    [Fact]
    public async Task Recovery_hands_over_every_unacknowledged_message_not_only_the_first_hundred()
    {
        // PR #14 item 14.
        await using var f = await StartAsync(1000);
        for (var i = 0; i < 130; i++)
        {
            await f.SendAsync($"message-{i:D3}");
        }
        await DeliverAsync(f);
        f.Files.EnsureDirectory();
        f.Files.WriteState(Previous(f, turnInProgress: true));
        f.Start();

        await Eventually(() => f.State is { State: RunnerStatus.Waiting, TurnInProgress: false } && f.Host.Turns.Count > 0, "recovery done", 30);
        await Task.Delay(200);

        var prompts = string.Join("\n", f.Host.Turns.Select(t => Arg(t, 4)));
        Assert.All(Enumerable.Range(0, 130), i => Assert.Contains($"message-{i:D3}", prompts, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_batch_too_big_for_one_prompt_runs_in_several_turns_without_new_messages()
    {
        // PR #14 second review (item 6): three 50 KiB bodies in one -p argument would fail with E2BIG.
        await using var f = await StartAsync();
        f.Files.EnsureDirectory();
        var attach = f.Files.TryLockSession()!;
        f.Start();
        await f.SendAsync("one " + new string('a', 50 * 1024));
        await Eventually(() => f.Events().Contains("attach_wait"), "attach_wait");
        await f.SendAsync("two " + new string('b', 50 * 1024));
        await f.SendAsync("three " + new string('c', 50 * 1024));
        attach.Dispose();

        await Eventually(() => f.Host.Turns.Count == 3, "three turns");

        var prompts = f.Host.Turns.Select(t => Arg(t, 4)).ToList();
        Assert.All(prompts, p => Assert.True(System.Text.Encoding.UTF8.GetByteCount(p) <= Prompts.MaxPromptBytes));
        Assert.Equal(["one", "two", "three"], prompts.Select(p => new[] { "one", "two", "three" }.Single(w => p.Contains("\"body\":\"" + w + " ", StringComparison.Ordinal))));
        await Eventually(() => f.State.State == RunnerStatus.Waiting && f.State.PendingMessages.Count == 0, "all handled");
    }

    [Fact]
    public async Task A_batch_acknowledged_while_attach_held_the_session_runs_no_turn()
    {
        // PR #14 second review (item 8): the human handled it in the attached session.
        await using var f = await StartAsync();
        f.Files.EnsureDirectory();
        var attach = f.Files.TryLockSession()!;
        f.Start();
        await f.SendAsync("handled while attached");
        await Eventually(() => f.Events().Contains("attach_wait"), "attach_wait");
        using (var agent = f.Api("be-dev"))
        {
            var inbox = await agent.InboxAsync(f.ProjectId, true, 50, CancellationToken.None);
            await agent.AckAsync(f.ProjectId, [.. inbox.Select(m => m.Id)], CancellationToken.None);
        }

        attach.Dispose();
        await Eventually(() => f.Events().Contains("batch_already_handled"), "batch_already_handled");
        await Eventually(() => f.State.State == RunnerStatus.Waiting, "waiting");

        Assert.Empty(f.Host.Turns);
        Assert.Empty(f.State.PendingMessages);
    }

    [Fact]
    public async Task Only_the_messages_still_unacknowledged_after_attach_reach_the_turn()
    {
        await using var f = await StartAsync();
        f.Files.EnsureDirectory();
        var attach = f.Files.TryLockSession()!;
        f.Start();
        await f.SendAsync("first-handled");
        await Eventually(() => f.Events().Contains("attach_wait"), "attach_wait");
        await f.SendAsync("second-open");
        using (var agent = f.Api("be-dev"))
        {
            var inbox = await agent.InboxAsync(f.ProjectId, true, 50, CancellationToken.None);
            await agent.AckAsync(f.ProjectId, [inbox.Single(m => m.Body == "first-handled").Id], CancellationToken.None);
        }

        attach.Dispose();
        await Eventually(() => f.Host.Turns.Count == 1, "turn");

        // second-open was read (so delivered) by the attached session's inbox: wait will not return it, the turn must.
        Assert.DoesNotContain("first-handled", Arg(f.Host.Turns.Single(), 4), StringComparison.Ordinal);
        Assert.Contains("second-open", Arg(f.Host.Turns.Single(), 4), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Attach_reports_held_work_once_and_a_later_directive_once(bool ordinaryNoticeFirst)
    {
        await using var f = await StartAsync();
        f.Timings = Fast with
        {
            AttachRefresh = TimeSpan.FromMilliseconds(50),
            AttachNotice = ordinaryNoticeFirst ? TimeSpan.FromMilliseconds(150) : TimeSpan.FromMinutes(5),
        };
        f.Files.EnsureDirectory();
        using var attach = f.Files.TryLockSession()!;
        using var human = f.Api("human");
        var ct = TestContext.Current.CancellationToken;
        async Task<List<MessageDto>> Notices() =>
            [.. (await human.InboxAsync(f.ProjectId, false, 50, ct)).Where(m => m.Thread == "runner-be-dev")];
        Task<MessageDto> Directive(string body) => human.SendAsync(f.ProjectId, new SendMessageRequest
        {
            To = ["be-dev"], Type = MessageType.Directive, Body = body,
        }, ct);
        f.Start();
        await f.SendAsync("initial work");
        await Eventually(() => f.Events().Contains("attach_wait"), "attached");
        if (ordinaryNoticeFirst)
        {
            await EventuallyAsync(async () => (await Notices()).Count == 1, "ordinary notice");
            Assert.Contains("1 message", (await Notices()).Single().Body);
        }
        await Directive("private directive one");
        var expected = ordinaryNoticeFirst ? 2 : 1;
        await EventuallyAsync(async () => (await Notices()).Count == expected, "directive notice");
        var notice = (await Notices()).Last();
        Assert.Equal(MessageType.Info, notice.Type);
        Assert.Contains("2 messages", notice.Body);
        Assert.Contains("directive", notice.Body);
        Assert.Contains("be-dev", notice.Body);
        Assert.DoesNotContain("private", notice.Body);
        var handled = await Directive("handled manually");
        await Eventually(() => f.State.PendingMessages.Count == 3, "new message persisted");
        using var agent = f.Api("be-dev");
        await agent.AckAsync(f.ProjectId, [handled.Id], ct);
        await Eventually(() => f.State.PendingMessages.Count == 2, "ack removed");
        Assert.Equal(expected, (await Notices()).Count);
        Assert.Empty(f.Host.Turns);
        attach.Dispose();
        await Eventually(() => !f.Host.Turns.IsEmpty, "resumed");
        var prompt = Arg(f.Host.Turns.First(), 4);
        Assert.Contains("initial work", prompt);
        Assert.Contains("private directive one", prompt);
        Assert.DoesNotContain("handled manually", prompt);
    }

    [Fact]
    public async Task No_turn_starts_while_someone_holds_the_session_lock()
    {
        await using var f = await StartAsync();
        f.Files.EnsureDirectory();
        var attach = f.Files.TryLockSession()!;
        f.Start();

        await f.SendAsync("work");
        await Eventually(() => f.Events().Contains("attach_wait"), "attach_wait");
        await Task.Delay(200);
        Assert.Empty(f.Host.Turns);

        attach.Dispose();
        await Eventually(() => f.Host.Turns.Count == 1, "turn after release");
    }

    [Fact]
    public async Task An_unreachable_server_backs_off_and_the_state_shows_it()
    {
        await using var f = await StartAsync();
        var down = $"http://127.0.0.1:{WaitCommandTests.ClosedPort()}";
        f.Connect = _ => Task.FromResult(TeamApiClient.Create(Cli.Offline(f.H.Dirs), down, "token"));
        f.Start();

        await Eventually(() => f.Events().Count(e => e == "server_unreachable") >= 2, "repeated server_unreachable");

        Assert.Contains("unreachable", f.State.LastError, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(f.Log(), e => (string?)e["event"] == "backoff");
        Assert.Equal(RunnerExit.Stopped, await f.StopAsync());
    }

    [Fact]
    public async Task A_refused_token_reconnects_once_and_the_runner_keeps_working()
    {
        await using var f = await StartAsync();
        var connects = 0;
        f.Connect = _ => Task.FromResult(Interlocked.Increment(ref connects) == 1
            ? TeamApiClient.Create(f.H.Environment(), Server, "not-a-token")
            : f.Api("be-dev"));
        f.Start();

        await f.SendAsync("hi");
        await Eventually(() => f.Host.Turns.Count == 1 && f.State.State == RunnerStatus.Waiting, "turn after reconnect");

        Assert.Equal(2, connects);
        Assert.Contains("reconnect", f.Events());
    }

    [Fact]
    public async Task The_log_records_the_runner_events_and_the_cli_output()
    {
        await using var f = await StartAsync();
        f.Start();
        await f.SendAsync("hi");
        await Eventually(() => f.Host.Turns.Count == 1 && f.State.State == RunnerStatus.Waiting, "turn");
        await f.StopAsync();

        var log = f.Log();
        Assert.Equal(["started", "joined", "waiting", "messages", "turn_start", "turn_end", "waiting", "stopping", "stopped"], f.Events());
        var start = log.Single(e => (string?)e["event"] == "turn_start");
        Assert.Equal(1, (int)start["turn"]!);
        Assert.Equal("turn", (string?)start["args"]![0]);
        Assert.Single(start["messages"]!.AsArray());
        Assert.Contains(log, e => (string?)e["kind"] == "cli" && (string?)e["line"] == "line from the fake cli" && (int)e["turn"]! == 1);
        Assert.Contains(log, e => (string?)e["kind"] == "cli_err" && (string?)e["line"] == "warning from the fake cli");
        var end = log.Single(e => (string?)e["event"] == "turn_end");
        Assert.Equal("ok", (string?)end["outcome"]);
        Assert.Equal(0, (int)end["exitCode"]!);
        Assert.NotNull(end["durationMs"]);
    }

    [Fact]
    public async Task The_runner_writes_agent_json_for_permit()
    {
        await using var f = await StartAsync();
        f.Start();
        await Eventually(() => f.Files.ReadState()?.State == RunnerStatus.Waiting, "waiting");

        var agent = f.Files.ReadAgent()!;
        Assert.Equal(f.ProjectId, agent.ProjectId);
        Assert.Equal(Server, agent.ServerUrl);
        Assert.Equal("be-dev", agent.Agent.Name);
    }

    [Fact]
    public async Task The_runner_records_the_permissions_it_was_started_with()
    {
        await using var f = await StartAsync();
        f.Agent = f.Agent with { Permissions = PermissionProfile.Edits, Allow = ["Bash(npm:*)"], Deny = ["Bash(git push:*)"], Model = "opus" };
        f.Start();
        await Eventually(() => f.Files.ReadState()?.State == RunnerStatus.Waiting, "waiting");

        var granted = f.State.GrantedPermissions!;
        Assert.Equal(PermissionProfile.Edits, granted.Permissions);
        Assert.False(granted.AcceptRisk);
        Assert.Equal(["Bash(npm:*)"], granted.Allow);
        Assert.Equal(["Bash(git push:*)"], granted.Deny);
        Assert.Equal("opus", granted.Model);
        Assert.Contains("\"grantedPermissions\"", File.ReadAllText(f.Files.StatePath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_second_runner_for_the_same_agent_does_not_start()
    {
        await using var f = await StartAsync();
        f.Start();
        await Eventually(() => f.Files.ReadState()?.State == RunnerStatus.Waiting, "waiting");

        Assert.Equal(RunnerExit.AlreadyRunning, await f.Loop().RunAsync(CancellationToken.None));
    }

    [Fact]
    public async Task A_stop_request_written_before_the_start_is_honoured()
    {
        await using var f = await StartAsync();
        f.Files.EnsureDirectory();
        f.Files.RequestStop(new StopRequest(false, DateTimeOffset.UtcNow.AddHours(-1)));
        f.Start();

        Assert.Equal(RunnerExit.Stopped, await f.Run!.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Empty(f.Host.Turns);
        Assert.False(File.Exists(f.Files.StopPath));
    }
}
