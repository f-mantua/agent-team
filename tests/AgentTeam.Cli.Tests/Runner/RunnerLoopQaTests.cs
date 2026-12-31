using System.Collections.Concurrent;
using AgentTeam.Cli.Client;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>QA regression tests for 005-BE2 (T-4) RunnerLoop: cases beyond the developer's tests.</summary>
public sealed class RunnerLoopQaTests : IAsyncLifetime
{
    private const string Server = "http://127.0.0.1:5199";

    private CliHarness h = null!;
    private string projectId = "";
    private RunnerFiles files = null!;
    private readonly Host host = new();
    private readonly Adapter adapter = new();
    private readonly CancellationTokenSource cts = new();
    private Task<RunnerExit>? run;

    public async ValueTask InitializeAsync()
    {
        h = await CliHarness.StartAsync();
        projectId = await h.SetupProjectAsync();
        await h.JoinAsync("be-dev");
        files = RunnerFiles.For(h.Dirs.DataDir, projectId, "be-dev");
    }

    public async ValueTask DisposeAsync()
    {
        if (run is { IsCompleted: false })
        {
            files.RequestStop(new StopRequest(true, DateTimeOffset.UtcNow));
            try
            {
                await run.WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (TimeoutException)
            {
                await cts.CancelAsync();
            }
        }

        cts.Dispose();
        await h.DisposeAsync();
    }

    /// <summary>
    /// Architect's answer on FR-010 (thread T-4): "A failed turn is retried with the same messages (plus any that arrived
    /// meanwhile, directives first)".
    /// </summary>
    [Fact]
    public async Task A_retried_turn_also_carries_the_messages_that_arrived_during_the_backoff()
    {
        var calls = 0;
        host.Turn = (_, _) => Task.FromResult(Interlocked.Increment(ref calls) == 1 ? 1 : 0);
        Start(new RunnerTimings { TurnBackoff = [TimeSpan.FromSeconds(2)], Poll = TimeSpan.FromMilliseconds(10), WaitPerCall = TimeSpan.FromSeconds(1) });
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Waiting, "waiting");

        await SendAsync("first: build");
        await Eventually(() => host.Turns.Count == 1 && files.ReadState()?.ConsecutiveFailures == 1, "first turn failed");
        await SendAsync("second: also run the tests");
        await Eventually(() => host.Turns.Count >= 2, "retry");

        var retry = Prompt(host.Turns.ElementAt(1));
        Assert.Contains("first: build", retry, StringComparison.Ordinal);
        Assert.Contains("second: also run the tests", retry, StringComparison.Ordinal);
    }

    /// <summary>
    /// adapters.md: the session id in the CLI output is checked, it must equal ours. A turn that reports another session
    /// (the CLI started or resumed a different one) must not mark our session as created nor count as a success.
    /// </summary>
    [Fact]
    public async Task A_turn_that_reports_another_session_id_is_not_a_success()
    {
        adapter.ReportedSession = _ => Guid.NewGuid().ToString();
        Start();
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Waiting, "waiting");

        await SendAsync("please build");
        await Eventually(() => host.Turns.Count >= 1 && files.ReadState() is { TurnInProgress: false, LastTurn.EndedAt: not null }, "turn ended");

        var state = files.ReadState()!;
        Assert.False(state.SessionCreated);
        Assert.Equal(TurnOutcome.Failed, state.LastTurn!.Outcome);
        Assert.True(state.ConsecutiveFailures >= 1);
        Assert.Matches(@"^CLI reported session [0-9a-f-]{36}, expected " + state.SessionId + "$", state.LastError ?? "");
    }

    /// <summary>runner.md decision: a session mismatch counts towards the 3 failures (normal backoff, then failed).</summary>
    [Fact]
    public async Task Repeated_session_mismatches_fail_the_runner_after_three_turns()
    {
        adapter.ReportedSession = _ => Guid.NewGuid().ToString();
        Start();
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Waiting, "waiting");

        await SendAsync("please build");
        var exit = await run!.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(RunnerExit.Failed, exit);
        Assert.Equal(3, host.Turns.Count);
        Assert.Equal(RunnerStatus.Failed, files.ReadState()!.State);
    }

    [Fact]
    public async Task A_turn_that_reports_our_session_id_creates_it()
    {
        adapter.ReportedSession = ours => ours;
        Start();
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Waiting, "waiting");

        await SendAsync("please build");
        await Eventually(() => files.ReadState() is { SessionCreated: true, State: RunnerStatus.Waiting }, "session created");

        Assert.Equal(TurnOutcome.Ok, files.ReadState()!.LastTurn!.Outcome);
    }

    /// <summary>
    /// A server error other than "unreachable" (e.g. the agent's token no longer valid) must not leave state.json saying
    /// `waiting` for a runner that is gone: `team runners` would show a live agent.
    /// </summary>
    [Fact]
    public async Task A_server_error_other_than_unreachable_ends_the_runner_in_a_visible_state()
    {
        var bad = TeamApiClient.Create(h.Environment(), Server, "not-a-valid-token");
        Start(connect: _ => Task.FromResult(bad));

        RunnerExit? exit = null;
        Exception? error = null;
        try
        {
            exit = await run!.WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (Exception ex) when (ex is not TimeoutException)
        {
            error = ex;
        }

        var state = files.ReadState()!;
        Assert.True(error is null, $"no exception may escape RunAsync: {error?.GetType().Name}: {error?.Message}");
        Assert.Equal(RunnerExit.Failed, exit);
        Assert.Equal(RunnerStatus.Failed, state.State);
        Assert.False(string.IsNullOrEmpty(state.LastError), "lastError should say why");
        Assert.Contains("failed", File.ReadAllText(files.LogPath), StringComparison.Ordinal);
    }

    /// <summary>runner.md decision: the runner honours every stop file, whatever its time (no "stale" heuristics).</summary>
    [Fact]
    public async Task A_stop_file_older_than_the_runner_is_honoured()
    {
        files.RequestStop(new StopRequest(false, DateTimeOffset.UtcNow.AddHours(-1)));
        Start();

        var exit = await run!.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(RunnerExit.Stopped, exit);
        Assert.Empty(host.Turns);
        Assert.False(File.Exists(files.StopPath));
    }

    // ---- helpers -----------------------------------------------------------------------------------------------

    private void Start(RunnerTimings? timings = null, Func<CancellationToken, Task<TeamApiClient>>? connect = null)
    {
        var loop = new RunnerLoop(new RunnerLoopOptions
        {
            Files = files,
            Agent = new RunnerAgent(projectId, Server, new AgentSpec { Name = "be-dev", Role = "dev", Cli = "fake", Workdir = "/work/shop" }),
            Adapter = adapter,
            Host = host,
            Connect = connect ?? (_ => Task.FromResult(TeamApiClient.Create(h.Environment(), Server, new CredentialStore(h.Dirs.DataDir).Get(projectId, "be-dev")))),
            TeamExecutable = "/opt/team/team",
            CliExecutable = "/usr/bin/fake",
            Timings = timings ?? new RunnerTimings
            {
                TurnBackoff = [TimeSpan.FromMilliseconds(50)],
                ServerBackoff = [TimeSpan.FromMilliseconds(50)],
                Poll = TimeSpan.FromMilliseconds(10),
                WaitPerCall = TimeSpan.FromSeconds(1),
            },
        });
        run = Task.Run(() => loop.RunAsync(cts.Token));
    }

    private async Task SendAsync(string body)
    {
        var res = await h.RunAsync("send", "be-dev", body);
        Assert.True(res.ExitCode == 0, res.Error);
    }

    private static string Prompt(CliInvocation invocation) => invocation.Arguments[^1];

    private static async Task Eventually(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting for: {what}");
            await Task.Delay(10);
        }
    }

    /// <summary>`fake --session-id|--resume &lt;id&gt; -p &lt;prompt&gt;`; reports the session id chosen by <see cref="ReportedSession"/>.</summary>
    private sealed class Adapter : ICliAdapter
    {
        private string ours = "";

        public Func<string, string?> ReportedSession { get; set; } = ours => ours;
        public ProviderDescriptor Descriptor { get; } = new("fake", CliKind.Other, SessionIdSource.Runner, false);
        public string ExecutableName => "fake";
        public Version MinimumVersion { get; } = new(1, 0, 0);
        public IReadOnlyList<(string Field, string Message)> Validate(AgentSpec agent) => [];
        public Version? ParseVersion(string versionOutput) => null;

        public CliInvocation BuildTurn(TurnRequest r)
        {
            ours = r.SessionId;
            return new(r.CliExecutable, [r.CreateSession ? "--session-id" : "--resume", r.SessionId, "-p", r.Prompt], r.Agent.Workdir,
                new Dictionary<string, string>());
        }

        public CliInvocation BuildAttach(TurnRequest r) => throw new NotSupportedException();

        public TurnReport Summarize(IReadOnlyList<string> stdout, IReadOnlyList<string> stderr, int exitCode) => exitCode == 0
            ? new TurnReport { Outcome = TurnOutcome.Ok, SessionId = ReportedSession(ours) }
            : new TurnReport { Outcome = TurnOutcome.Failed, SessionId = ReportedSession(ours), Error = $"exit {exitCode}" };

        public string? Describe(string stdoutLine) => null;
    }

    private sealed class Host : IProcessHost
    {
        public ConcurrentQueue<CliInvocation> Turns { get; } = new();
        public Func<CliInvocation, CancellationToken, Task<int>> Turn { get; set; } = (_, _) => Task.FromResult(0);

        public async Task<ProcessResult> RunAsync(CliInvocation invocation, Action<string> onStdout, Action<string> onStderr, CancellationToken ct)
        {
            Turns.Enqueue(invocation);
            try
            {
                return new ProcessResult(await Turn(invocation, ct), false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return new ProcessResult(130, true);
            }
        }

        public Task<int> RunInteractiveAsync(CliInvocation invocation, CancellationToken ct) => throw new NotSupportedException();
        public int StartDetached(CliInvocation invocation) => throw new NotSupportedException();
    }
}
