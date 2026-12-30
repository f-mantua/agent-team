using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;
using static AgentTeam.Cli.Tests.Runner.SessionOutput;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>
/// What a first turn leaves behind, by what the CLI said about its session and by how the turn ended: is the session created,
/// is the turn a failure, and does the next turn create or resume. Records today's behaviour, on a controlled clock.
/// </summary>
public abstract class RunnerSessionOutcomeTests : RunnerScenario
{
    protected const string OtherSession = "01a28918-d73c-7831-85bc-09ca13defc57";

    private readonly TaskCompletionSource blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);

    protected RunnerSessionOutcomeTests(ICliAdapter adapter, string cli)
        : base(adapter, new AgentSpec { Name = "be-dev", Role = "dev", Cli = cli, Workdir = "/work/shop" }) => Clock = new SteppedClock();

    public enum End
    {
        Ok,
        Failed,
        Interrupted,
        TimedOut,
        SignedOut,
        CannotRun,
    }

    /// <summary>What the CLI prints about its session; <paramref name="reports"/> is a word of the test's rows.</summary>
    protected abstract string? SessionLine(CliInvocation invocation, string reports);

    protected abstract string ResultLine(CliInvocation invocation, string reports);

    protected abstract string SignedOutLine { get; }

    /// <summary>Runs one first turn; then the turn that follows, by itself after a failure, else for a new message.</summary>
    protected async Task CheckAsync(string reports, End end, TurnOutcome outcome, bool created)
    {
        var turns = 0;
        Host.Turn = async (invocation, stdout, stderr, ct) =>
        {
            if (Interlocked.Increment(ref turns) > 1)
            {
                await Task.Delay(Timeout.Infinite, ct); // only how it was started matters
            }
            if (SessionLine(invocation, reports) is { } line)
            {
                stdout(line);
            }
            return await EndAsync(end, invocation, reports, stdout, stderr, ct);
        };
        Start(end == End.TimedOut ? Stepped with { TurnTimeoutUnit = TimeSpan.FromMinutes(1) } : Stepped);
        await WaitingAsync();
        await SendAsync("please build");
        if (end is End.Interrupted or End.TimedOut)
        {
            await blocked.Task.WaitAsync(TimeSpan.FromSeconds(10));
            if (end == End.Interrupted)
            {
                files.RequestInterrupt(new InterruptRequest("attach", Clock!.GetUtcNow()));
            }
            Clock!.Advance(SteppedClock.Never); // the runner looks at its files and at the turn's time
        }
        await Eventually(() => files.ReadState() is { TurnInProgress: false, LastTurn.EndedAt: not null }, "first turn over");

        var failed = outcome is TurnOutcome.Failed or TurnOutcome.Timeout or TurnOutcome.AuthFailed;
        Assert.Equal((outcome, created, failed ? 1 : 0), (State.LastTurn!.Outcome, State.SessionCreated, State.ConsecutiveFailures));
        if (outcome == TurnOutcome.AuthFailed)
        {
            Assert.Equal(RunnerExit.Failed, await run!.WaitAsync(TimeSpan.FromSeconds(10)));
            return;
        }
        if (failed)
        {
            await Clock!.SleepThroughAsync(TimeSpan.FromSeconds(30));
        }
        else
        {
            await WaitingAsync();
            await SendAsync("and test");
        }
        await Eventually(() => Host.Turns.Count == 2, "next turn");
        Assert.Equal(created, Resumes(Host.Turns.Last()));
    }

    private async Task<int> EndAsync(End end, CliInvocation invocation, string reports, Action<string> stdout, Action<string> stderr, CancellationToken ct)
    {
        switch (end)
        {
            case End.Ok:
                stdout(ResultLine(invocation, reports));
                return 0;
            case End.Failed:
                stderr("Error: something broke");
                return 1;
            case End.SignedOut:
                stderr(SignedOutLine);
                return 1;
            case End.CannotRun:
                throw new IOException("no such process");
            default:
                blocked.SetResult();
                await Task.Delay(Timeout.Infinite, ct);
                return 0;
        }
    }
}

/// <summary>The runner chooses the id (Claude; Copilot is the same): created once the CLI confirms it, or a turn ends well.</summary>
public sealed class RunnerChosenSessionOutcomeTests() : RunnerSessionOutcomeTests(new ClaudeAdapter(), "claude")
{
    protected override string SignedOutLine => "Invalid API key";

    protected override string? SessionLine(CliInvocation invocation, string reports) => reports switch
    {
        "ours" => ClaudeInit(SessionOf(invocation)),
        "another" => ClaudeInit(OtherSession),
        _ => null,
    };

    protected override string ResultLine(CliInvocation invocation, string reports) => reports switch
    {
        "ours" => ClaudeResult(SessionOf(invocation)),
        "another" => ClaudeResult(OtherSession),
        _ => """{"type":"result","subtype":"success","is_error":false,"result":"done"}""",
    };

    [Theory]
    [InlineData("nothing", End.Ok, TurnOutcome.Ok, true)]
    [InlineData("nothing", End.Failed, TurnOutcome.Failed, false)]
    [InlineData("nothing", End.Interrupted, TurnOutcome.Interrupted, false)]
    [InlineData("nothing", End.TimedOut, TurnOutcome.Timeout, false)]
    [InlineData("nothing", End.SignedOut, TurnOutcome.AuthFailed, false)]
    [InlineData("nothing", End.CannotRun, TurnOutcome.Failed, false)]
    [InlineData("ours", End.Ok, TurnOutcome.Ok, true)]
    [InlineData("ours", End.Failed, TurnOutcome.Failed, true)]
    [InlineData("ours", End.Interrupted, TurnOutcome.Interrupted, true)]
    [InlineData("ours", End.TimedOut, TurnOutcome.Timeout, true)]
    [InlineData("ours", End.SignedOut, TurnOutcome.AuthFailed, true)]
    [InlineData("ours", End.CannotRun, TurnOutcome.Failed, false)] // what it had printed is not looked at
    [InlineData("another", End.Ok, TurnOutcome.Failed, false)] // it worked on a session that is not ours
    [InlineData("another", End.Failed, TurnOutcome.Failed, false)]
    [InlineData("another", End.Interrupted, TurnOutcome.Interrupted, false)]
    [InlineData("another", End.TimedOut, TurnOutcome.Timeout, false)]
    [InlineData("another", End.SignedOut, TurnOutcome.AuthFailed, false)]
    public async Task The_first_turn_creates_the_session_only_when_the_cli_confirms_it(string reports, End end, TurnOutcome outcome, bool created)
    {
        await CheckAsync(reports, end, outcome, created);

        Assert.All(Host.Turns, t => Assert.Equal(State.SessionId, SessionOf(t))); // the id never changes
    }
}

/// <summary>The CLI chooses the id (Codex): the session is the one it reports while it runs, however the turn ends.</summary>
public sealed class CliChosenSessionOutcomeTests() : RunnerSessionOutcomeTests(new CodexAdapter(), "codex")
{
    protected override string SignedOutLine => "Error: Not logged in. Run `codex login` or set CODEX_API_KEY.";

    protected override string? SessionLine(CliInvocation invocation, string reports) => reports switch
    {
        "a thread" => CodexStarted(OtherSession),
        "not an id" => CodexStarted("--dangerously-bypass-approvals-and-sandbox"),
        _ => null,
    };

    protected override string ResultLine(CliInvocation invocation, string reports) => CodexCompleted();

    [Theory]
    [InlineData("nothing", End.Ok, TurnOutcome.Ok, false)]
    [InlineData("nothing", End.Failed, TurnOutcome.Failed, false)]
    [InlineData("nothing", End.Interrupted, TurnOutcome.Interrupted, false)]
    [InlineData("nothing", End.TimedOut, TurnOutcome.Timeout, false)]
    [InlineData("nothing", End.SignedOut, TurnOutcome.AuthFailed, false)]
    [InlineData("nothing", End.CannotRun, TurnOutcome.Failed, false)]
    [InlineData("a thread", End.Ok, TurnOutcome.Ok, true)]
    [InlineData("a thread", End.Failed, TurnOutcome.Failed, true)]
    [InlineData("a thread", End.Interrupted, TurnOutcome.Interrupted, true)]
    [InlineData("a thread", End.TimedOut, TurnOutcome.Timeout, true)]
    [InlineData("a thread", End.SignedOut, TurnOutcome.AuthFailed, true)]
    [InlineData("a thread", End.CannotRun, TurnOutcome.Failed, true)]
    [InlineData("not an id", End.Ok, TurnOutcome.Ok, false)]
    [InlineData("not an id", End.Failed, TurnOutcome.Failed, false)]
    [InlineData("not an id", End.Interrupted, TurnOutcome.Interrupted, false)]
    public async Task The_first_turn_adopts_the_thread_the_cli_reports(string reports, End end, TurnOutcome outcome, bool created)
    {
        await CheckAsync(reports, end, outcome, created);

        Assert.Equal(created ? OtherSession : "", State.SessionId);
    }
}
