using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;
using static AgentTeam.Cli.Tests.Runner.SessionOutput;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>
/// 008 T006 (research R1): a CLI that chooses the session id (Codex `thread_id`): the first turn has no id, the runner
/// reads it from the stream, stores it at once and resumes it; Claude and Copilot keep their own ids (T-21 tests).
/// Real <see cref="CodexAdapter"/>, fake process.
/// </summary>
public sealed class RunnerCodexSessionTests() : RunnerScenario(new CodexAdapter(),
    new AgentSpec { Name = "be-dev", Role = "dev", Cli = "codex", Workdir = "/work/shop" })
{
    private const string Thread = "01a28915-2226-7612-a506-f1e03bd9ea70";

    [Fact]
    public async Task The_first_turn_has_no_session_id_and_the_one_the_cli_reports_is_stored_while_the_turn_still_runs()
    {
        Host.Turn = async (_, stdout, _, ct) =>
        {
            stdout(CodexStarted(Thread));
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        };
        Start();
        await WaitingAsync();
        Assert.Equal("", files.ReadState()!.SessionId);
        Assert.False(files.ReadState()!.SessionCreated);

        await SendAsync("please build");

        await Eventually(() => files.ReadState() is { SessionCreated: true }, "session recorded from thread.started");
        var state = files.ReadState()!;
        Assert.Equal(Thread, state.SessionId);
        Assert.True(state.TurnInProgress, "recorded at once, not at the end of the turn");
        var turn = Assert.Single(Host.Turns);
        Assert.Equal("exec", turn.Arguments[0]);
        Assert.DoesNotContain("resume", turn.Arguments);
        Assert.DoesNotContain(Thread, turn.Arguments);
    }

    [Fact]
    public async Task The_next_message_resumes_that_thread_and_an_ok_turn_is_not_failed_for_having_a_cli_chosen_id()
    {
        Host.Turn = (_, stdout, _, _) =>
        {
            stdout(CodexStarted(Thread));
            stdout(CodexCompleted());
            return Task.FromResult(0);
        };
        Start();
        await WaitingAsync();

        await SendAsync("first");
        await Eventually(() => Host.Turns.Count == 1 && files.ReadState() is { TurnInProgress: false, LastTurn.EndedAt: not null }, "first turn done");
        Assert.Equal(TurnOutcome.Ok, files.ReadState()!.LastTurn!.Outcome);
        Assert.Equal(0, files.ReadState()!.ConsecutiveFailures);
        await SendAsync("second");
        await Eventually(() => Host.Turns.Count == 2 && files.ReadState() is { TurnInProgress: false, State: RunnerStatus.Waiting }, "second turn done");

        var second = Host.Turns.Last();
        Assert.Equal(["exec", "resume"], second.Arguments.Take(2));
        Assert.Contains(Thread, second.Arguments);
        Assert.Equal(Thread, files.ReadState()!.SessionId);
        Assert.Equal(TurnOutcome.Ok, files.ReadState()!.LastTurn!.Outcome);
    }

    [Fact]
    public async Task A_first_turn_that_ends_before_any_thread_started_leaves_no_session_and_the_next_turn_creates_again()
    {
        Host.Turn = (_, _, stderr, _) =>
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
        await WaitingAsync();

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
        Host.Turn = (_, stdout, _, _) =>
        {
            if (badId.Length > 0)
                stdout(CodexStarted(badId));
            stdout(CodexCompleted());
            return Task.FromResult(0);
        };
        Start();
        await WaitingAsync();

        await SendAsync("first");
        await Eventually(() => Host.Turns.Count == 1 && files.ReadState() is { TurnInProgress: false, LastTurn.EndedAt: not null }, "first turn done");

        var state = files.ReadState()!;
        Assert.False(state.SessionCreated);
        Assert.Equal("", state.SessionId);
        await SendAsync("second");
        await Eventually(() => Host.Turns.Count == 2 && files.ReadState() is { TurnInProgress: false, State: RunnerStatus.Waiting }, "second turn done");
        Assert.DoesNotContain("resume", Host.Turns.Last().Arguments);
        Assert.DoesNotContain("--dangerously-bypass-approvals-and-sandbox", Host.Turns.Last().Arguments);
    }

    [Fact]
    public async Task A_turn_that_fails_after_thread_started_still_created_the_session()
    {
        Host.Turn = (_, stdout, stderr, _) =>
        {
            stdout(CodexStarted(Thread));
            stderr("Error: model overloaded");
            return Task.FromResult(1);
        };
        Start(new RunnerTimings
        {
            TurnBackoff = [TimeSpan.FromSeconds(30)],
            Poll = TimeSpan.FromMilliseconds(10),
            WaitPerCall = TimeSpan.FromSeconds(1),
        });
        await WaitingAsync();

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
        Host.Turn = (invocation, stdout, _, _) =>
        {
            stdout(CodexStarted(invocation.Arguments.Contains("resume") ? Other : Thread));
            stdout(CodexCompleted());
            return Task.FromResult(0);
        };
        Start();
        await WaitingAsync();
        await SendAsync("first");
        await Eventually(() => Host.Turns.Count == 1 && files.ReadState() is { TurnInProgress: false, LastTurn.EndedAt: not null }, "first done");

        await SendAsync("second");
        await Eventually(() => Host.Turns.Count == 2 && files.ReadState() is { TurnInProgress: false, SessionId: Other }, "second done");

        Assert.Equal(TurnOutcome.Ok, files.ReadState()!.LastTurn!.Outcome);
        var log = File.ReadAllText(files.LogPath);
        Assert.Contains("session_changed", log, StringComparison.Ordinal);
        await SendAsync("third");
        await Eventually(() => Host.Turns.Count == 3, "third turn");
        Assert.Contains(Other, Host.Turns.Last().Arguments);
    }

    [Fact]
    public async Task Fresh_restart_discards_old_thread_before_first_turn()
    {
        files.WriteState(new RunnerState
        {
            Agent = Spec.Name, ProjectId = projectId, Cli = "codex", Pid = 1, State = RunnerStatus.Stopped,
            Since = DateTimeOffset.UtcNow, SessionId = Thread, SessionCreated = true,
        });
        Start(spec: Spec with { NewSession = true });
        await WaitingAsync();
        Assert.Empty(files.ReadState()!.SessionId);
        Assert.False(files.ReadState()!.SessionCreated);
        Assert.Empty(Host.Turns);
    }
}
