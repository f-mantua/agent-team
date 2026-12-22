using System.Collections.Concurrent;
using AgentTeam.Cli.Client;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>
/// 008 T006 (research R1): a CLI that chooses the session id (Codex `thread_id`): the first turn has no id, the runner
/// reads it from the stream, stores it at once and resumes it; Claude and Copilot keep their own ids (T-21 tests).
/// Real <see cref="CodexAdapter"/>, fake process.
/// </summary>
public sealed class RunnerCodexSessionTests : IAsyncLifetime
{
    private const string Server = "http://127.0.0.1:5199";
    private const string Thread = "01a28915-2226-7612-a506-f1e03bd9ea70";
    private static readonly AgentSpec Spec = new() { Name = "be-dev", Role = "dev", Cli = "codex", Workdir = "/work/shop" };

    private CliHarness h = null!;
    private string projectId = "";
    private RunnerFiles files = null!;
    private readonly Host host = new();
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

    [Fact]
    public async Task The_first_turn_has_no_session_id_and_the_one_the_cli_reports_is_stored_while_the_turn_still_runs()
    {
        host.Turn = async (_, stdout, _, ct) =>
        {
            stdout(Started(Thread));
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        };
        Start();
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Waiting, "waiting");
        Assert.Equal("", files.ReadState()!.SessionId);
        Assert.False(files.ReadState()!.SessionCreated);

        await SendAsync("please build");

        await Eventually(() => files.ReadState() is { SessionCreated: true }, "session recorded from thread.started");
        var state = files.ReadState()!;
        Assert.Equal(Thread, state.SessionId);
        Assert.True(state.TurnInProgress, "recorded at once, not at the end of the turn");
        var turn = Assert.Single(host.Turns);
        Assert.Equal("exec", turn.Arguments[0]);
        Assert.DoesNotContain("resume", turn.Arguments);
        Assert.DoesNotContain(Thread, turn.Arguments);
    }

    [Fact]
    public async Task The_next_message_resumes_that_thread_and_an_ok_turn_is_not_failed_for_having_a_cli_chosen_id()
    {
        host.Turn = (_, stdout, _, _) =>
        {
            stdout(Started(Thread));
            stdout(Completed());
            return Task.FromResult(0);
        };
        Start();
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Waiting, "waiting");

        await SendAsync("first");
        await Eventually(() => host.Turns.Count == 1 && files.ReadState() is { TurnInProgress: false, LastTurn.EndedAt: not null }, "first turn done");
        Assert.Equal(TurnOutcome.Ok, files.ReadState()!.LastTurn!.Outcome);
        Assert.Equal(0, files.ReadState()!.ConsecutiveFailures);
        await SendAsync("second");
        await Eventually(() => host.Turns.Count == 2 && files.ReadState() is { TurnInProgress: false, State: RunnerStatus.Waiting }, "second turn done");

        var second = host.Turns.Last();
        Assert.Equal(["exec", "resume"], second.Arguments.Take(2));
        Assert.Contains(Thread, second.Arguments);
        Assert.Equal(Thread, files.ReadState()!.SessionId);
        Assert.Equal(TurnOutcome.Ok, files.ReadState()!.LastTurn!.Outcome);
    }

    [Fact]
    public async Task A_first_turn_that_ends_before_any_thread_started_leaves_no_session_and_the_next_turn_creates_again()
    {
        host.Turn = (_, _, stderr, _) =>
        {
            stderr("Error: Not logged in. Run `codex login` or set CODEX_API_KEY.");
            return Task.FromResult(1);
        };
        Start(new RunnerTimings
        {
            TurnBackoff = [TimeSpan.FromMilliseconds(50)],
            Poll = TimeSpan.FromMilliseconds(10),
            WaitPerCall = TimeSpan.FromSeconds(1),
        });
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Waiting, "waiting");

        await SendAsync("please build");
        await Eventually(() => files.ReadState() is { LastTurn.EndedAt: not null }, "turn ended");

        var state = files.ReadState()!;
        Assert.Equal(TurnOutcome.AuthFailed, state.LastTurn!.Outcome);
        Assert.False(state.SessionCreated);
        Assert.Equal("", state.SessionId);
    }

    /// <summary>pr-reviewer, 008 finding 2: an ok turn that never reported a thread must not become "created" with an empty id.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("--dangerously-bypass-approvals-and-sandbox")]
    [InlineData("-c")]
    public async Task An_ok_turn_without_a_valid_thread_id_does_not_create_a_session_and_the_next_turn_creates_again(string badId)
    {
        host.Turn = (_, stdout, _, _) =>
        {
            if (badId.Length > 0)
                stdout(Started(badId));
            stdout(Completed());
            return Task.FromResult(0);
        };
        Start();
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Waiting, "waiting");

        await SendAsync("first");
        await Eventually(() => host.Turns.Count == 1 && files.ReadState() is { TurnInProgress: false, LastTurn.EndedAt: not null }, "first turn done");

        var state = files.ReadState()!;
        Assert.False(state.SessionCreated);
        Assert.Equal("", state.SessionId);
        await SendAsync("second");
        await Eventually(() => host.Turns.Count == 2 && files.ReadState() is { TurnInProgress: false, State: RunnerStatus.Waiting }, "second turn done");
        Assert.DoesNotContain("resume", host.Turns.Last().Arguments);
        Assert.DoesNotContain("--dangerously-bypass-approvals-and-sandbox", host.Turns.Last().Arguments);
    }

    [Fact]
    public async Task A_turn_that_fails_after_thread_started_still_created_the_session()
    {
        host.Turn = (_, stdout, stderr, _) =>
        {
            stdout(Started(Thread));
            stderr("Error: model overloaded");
            return Task.FromResult(1);
        };
        Start(new RunnerTimings
        {
            TurnBackoff = [TimeSpan.FromSeconds(30)],
            Poll = TimeSpan.FromMilliseconds(10),
            WaitPerCall = TimeSpan.FromSeconds(1),
        });
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Waiting, "waiting");

        await SendAsync("please build");
        await Eventually(() => files.ReadState() is { ConsecutiveFailures: 1, LastTurn.EndedAt: not null }, "failure counted");

        var state = files.ReadState()!;
        Assert.True(state.SessionCreated);
        Assert.Equal(Thread, state.SessionId);
    }

    [Fact]
    public async Task A_resume_that_reports_another_thread_replaces_the_stored_one_and_logs_it()
    {
        const string Other = "01a28918-d73c-7831-85bc-09ca13defc57";
        host.Turn = (invocation, stdout, _, _) =>
        {
            stdout(Started(invocation.Arguments.Contains("resume") ? Other : Thread));
            stdout(Completed());
            return Task.FromResult(0);
        };
        Start();
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Waiting, "waiting");
        await SendAsync("first");
        await Eventually(() => host.Turns.Count == 1 && files.ReadState() is { TurnInProgress: false, LastTurn.EndedAt: not null }, "first done");

        await SendAsync("second");
        await Eventually(() => host.Turns.Count == 2 && files.ReadState() is { TurnInProgress: false, SessionId: Other }, "second done");

        Assert.Equal(TurnOutcome.Ok, files.ReadState()!.LastTurn!.Outcome);
        var log = File.ReadAllText(files.LogPath);
        Assert.Contains("session_changed", log, StringComparison.Ordinal);
        await SendAsync("third");
        await Eventually(() => host.Turns.Count == 3, "third turn");
        Assert.Contains(Other, host.Turns.Last().Arguments);
    }

    // ---- helpers -----------------------------------------------------------------------------------------------

    private static string Started(string thread) => $$"""{"type":"thread.started","thread_id":"{{thread}}"}""";

    private static string Completed() =>
        """{"type":"turn.completed","usage":{"input_tokens":10,"cached_input_tokens":5,"output_tokens":2,"reasoning_output_tokens":0}}""";

    [Fact]
    public async Task Fresh_restart_discards_old_thread_before_first_turn()
    {
        files.WriteState(new RunnerState
        {
            Agent = Spec.Name, ProjectId = projectId, Cli = "codex", Pid = 1, State = RunnerStatus.Stopped,
            Since = DateTimeOffset.UtcNow, SessionId = Thread, SessionCreated = true,
        });
        Start(fresh: true);
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Waiting, "waiting");
        Assert.Empty(files.ReadState()!.SessionId);
        Assert.False(files.ReadState()!.SessionCreated);
        Assert.Empty(host.Turns);
    }

    private void Start(RunnerTimings? timings = null, bool fresh = false)
    {
        var loop = new RunnerLoop(new RunnerLoopOptions
        {
            Files = files,
            Agent = new RunnerAgent(projectId, Server, Spec with { NewSession = fresh }),
            Adapter = new CodexAdapter(),
            Host = host,
            Connect = _ => Task.FromResult(TeamApiClient.Create(h.Environment(), Server, new CredentialStore(h.Dirs.DataDir).Get(projectId, "be-dev"))),
            TeamExecutable = "/opt/team/team",
            CliExecutable = "/usr/bin/codex",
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

    private static async Task Eventually(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting for: {what}");
            await Task.Delay(10);
        }
    }

    private sealed class Host : IProcessHost
    {
        public ConcurrentQueue<CliInvocation> Turns { get; } = new();

        public Func<CliInvocation, Action<string>, Action<string>, CancellationToken, Task<int>> Turn { get; set; } =
            (_, _, _, _) => Task.FromResult(0);

        public async Task<ProcessResult> RunAsync(CliInvocation invocation, Action<string> onStdout, Action<string> onStderr, CancellationToken ct)
        {
            Turns.Enqueue(invocation);
            try
            {
                return new ProcessResult(await Turn(invocation, onStdout, onStderr, ct), false);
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
