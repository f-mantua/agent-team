using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;
using static AgentTeam.Cli.Tests.Runner.SessionOutput;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>
/// The next start after a first turn that never finished: what becomes of the session and of the message (FR-013, T-21).
/// Records today's behaviour, on a controlled clock.
/// </summary>
public abstract class RunnerRecoveryTests : RunnerScenario
{
    protected const string Introduction = "You are be-dev, role dev";

    protected RunnerRecoveryTests(ICliAdapter adapter, string cli)
        : base(adapter, new AgentSpec { Name = "be-dev", Role = "dev", Cli = cli, Workdir = "/work/shop" }) => Clock = new SteppedClock();

    /// <summary>The first turn prints its session and is still at work when the runner is shut down.</summary>
    protected async Task ShutDownDuringTheFirstTurnAsync(Func<CliInvocation, string> sessionLine)
    {
        var printed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Host.Turn = async (invocation, stdout, _, ct) =>
        {
            stdout(sessionLine(invocation));
            printed.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        };
        Start(Stepped);
        await SendAsync("please build");
        await printed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await ShutDownAsync();
        Assert.Equal((RunnerStatus.Stopped, false, 1), (State.State, State.TurnInProgress, State.PendingMessages.Count));
    }

    /// <summary>The state file of a runner that was killed during a turn.</summary>
    protected void KilledDuringATurn(string sessionId, bool sessionCreated) => files.WriteState(new RunnerState
    {
        Agent = Spec.Name,
        ProjectId = projectId,
        Cli = Spec.Cli,
        Pid = 1,
        State = RunnerStatus.Running,
        Since = Clock!.GetUtcNow(),
        SessionId = sessionId,
        SessionCreated = sessionCreated,
        TurnInProgress = true,
    });

    protected Task RecoveredAsync(int turns) => Eventually(() => Host.Turns.Count == turns
        && files.ReadState() is { State: RunnerStatus.Waiting, TurnInProgress: false, PendingMessages.Count: 0 }, $"recovered after {turns} turns");

    protected static string AllArguments(CliInvocation invocation) => string.Join('\n', invocation.Arguments);
}

public sealed class RunnerChosenSessionRecoveryTests() : RunnerRecoveryTests(new ClaudeAdapter(), "claude")
{
    private const string Session = "6f1c2f0e-8f6e-4a53-9d0b-0d6f7d2f3a11";

    /// <summary>
    /// A shutdown, unlike a stop or a failure, does not record that the CLI had created the session. The next start creates it
    /// again, the CLI refuses, and the repair of T-21 resumes it.
    /// </summary>
    [Fact]
    public async Task After_a_shutdown_the_session_is_created_again_refused_and_then_resumed()
    {
        await ShutDownDuringTheFirstTurnAsync(i => ClaudeInit(SessionOf(i)));
        Assert.False(State.SessionCreated);
        RefuseToCreate();

        Start(Stepped);
        await RecoveredAsync(3);

        var turns = Host.Turns.ToList();
        Assert.Equal([false, false, true], turns.Select(Resumes));
        Assert.Single(turns.Select(SessionOf).Distinct());
        Assert.All(turns, t => Assert.Contains(Introduction, AllArguments(t), StringComparison.Ordinal)); // also the resumed one
        Assert.All(turns.Skip(1), t => Assert.Contains(Prompts.RecoveryLine, AllArguments(t), StringComparison.Ordinal));
        Assert.Equal((true, 0), (State.SessionCreated, State.ConsecutiveFailures));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task After_a_kill_the_state_file_decides_between_create_and_resume(bool created)
    {
        await SendAsync("please build");
        KilledDuringATurn(Session, created);
        Host.Turn = (invocation, stdout, _, _) => Ok(invocation, stdout);

        Start(Stepped);
        await RecoveredAsync(1);

        var turn = Assert.Single(Host.Turns);
        Assert.Equal((created, Session), (Resumes(turn), SessionOf(turn)));
        Assert.Contains(Prompts.RecoveryLine, AllArguments(turn), StringComparison.Ordinal);
        Assert.Contains("please build", AllArguments(turn), StringComparison.Ordinal);
        Assert.Equal(!created, AllArguments(turn).Contains(Introduction, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_recovery_turn_that_fails_is_retried_as_a_recovery_turn()
    {
        await SendAsync("please build");
        KilledDuringATurn(Session, sessionCreated: true);
        Host.Turn = (invocation, stdout, stderr, _) =>
        {
            if (Host.Turns.Count > 1)
            {
                return Ok(invocation, stdout);
            }
            stderr("Error: something broke");
            return Task.FromResult(1);
        };

        Start(Stepped);
        await Clock!.SleepThroughAsync(TimeSpan.FromSeconds(30));
        await RecoveredAsync(2);

        Assert.All(Host.Turns, t => Assert.Contains(Prompts.RecoveryLine, AllArguments(t), StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_restart_forgets_the_failures_of_the_runner_before()
    {
        Host.Turn = (_, _, stderr, _) =>
        {
            stderr("Error: something broke");
            return Task.FromResult(1);
        };
        Start(Stepped);
        await SendAsync("please build");
        await Clock!.SleepThroughAsync(TimeSpan.FromSeconds(30));
        await Clock.SleepsAsync(TimeSpan.FromMinutes(2)); // two failures: one more would stop it
        await ShutDownAsync();

        Start(Stepped);

        await Clock.SleepsAsync(TimeSpan.FromSeconds(30));
        Assert.Equal((3, 1), (Host.Turns.Count, State.ConsecutiveFailures));
    }

    /// <summary>
    /// One repair per batch: when the CLI refuses to create the session and then does not find it, the runner keeps resuming
    /// until its failures are used up.
    /// </summary>
    [Fact]
    public async Task A_session_that_can_be_neither_created_nor_resumed_is_repaired_once_and_then_fails()
    {
        Host.Turn = (invocation, _, stderr, _) =>
        {
            var id = SessionOf(invocation);
            stderr(Resumes(invocation) ? $"No conversation found with session ID: {id}" : $"Error: Session ID {id} is already in use.");
            return Task.FromResult(1);
        };
        Start(Stepped);
        await SendAsync("please build");

        await Clock!.SleepThroughAsync(TimeSpan.FromSeconds(30));
        await Clock.SleepThroughAsync(TimeSpan.FromMinutes(2));

        Assert.Equal(RunnerExit.Failed, await run!.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal([false, true, true, true], Host.Turns.Select(Resumes));
        Assert.True(State.SessionCreated);
    }

    private void RefuseToCreate() => Host.Turn = (invocation, stdout, stderr, _) =>
    {
        if (Resumes(invocation))
        {
            return Ok(invocation, stdout);
        }
        stderr($"Error: Session ID {SessionOf(invocation)} is already in use.");
        return Task.FromResult(1);
    };

    private static Task<int> Ok(CliInvocation invocation, Action<string> stdout)
    {
        stdout(ClaudeInit(SessionOf(invocation)));
        stdout(ClaudeResult(SessionOf(invocation)));
        return Task.FromResult(0);
    }
}

public sealed class CliChosenSessionRecoveryTests() : RunnerRecoveryTests(new CodexAdapter(), "codex")
{
    private const string Thread = "01a28915-2226-7612-a506-f1e03bd9ea70";

    /// <summary>The thread is stored as soon as it is read, so even a shutdown keeps it.</summary>
    [Fact]
    public async Task After_a_shutdown_the_reported_thread_is_resumed_at_once()
    {
        await ShutDownDuringTheFirstTurnAsync(_ => CodexStarted(Thread));
        Assert.Equal((Thread, true), (State.SessionId, State.SessionCreated));
        CompleteTurns();

        Start(Stepped);
        await RecoveredAsync(2);

        Assert.True(Resumes(Host.Turns.Last()));
        Assert.Contains(Thread, Host.Turns.Last().Arguments);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData(Thread, true)]
    public async Task After_a_kill_the_state_file_decides_between_create_and_resume(string thread, bool created)
    {
        await SendAsync("please build");
        KilledDuringATurn(thread, created);
        CompleteTurns();

        Start(Stepped);
        await RecoveredAsync(1);

        var turn = Assert.Single(Host.Turns);
        Assert.Equal((created, created), (Resumes(turn), turn.Arguments.Contains(Thread)));
        Assert.Contains(Prompts.RecoveryLine, AllArguments(turn), StringComparison.Ordinal);
    }

    private void CompleteTurns() => Host.Turn = (_, stdout, _, _) =>
    {
        stdout(CodexStarted(Thread));
        stdout(CodexCompleted());
        return Task.FromResult(0);
    };
}
