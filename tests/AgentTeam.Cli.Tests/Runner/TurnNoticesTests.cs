using System.Net;
using System.Text;
using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;
using static AgentTeam.Cli.Tests.Runner.SessionOutput;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>
/// The agent learns in its next turn what the human answered in its place (specs/012-answer-for-agent/contracts/answer-in-place.md,
/// "The runner's prompt"): no turn is spent on it, and nothing loses it.
/// </summary>
public sealed class TurnNoticesTests() : RunnerScenario(new ClaudeAdapter(),
    new AgentSpec { Name = "be-dev", Role = "dev", Cli = "claude", Workdir = "/work/shop" })
{
    /// <summary>What the server answers to a call about notices; null lets the call through.</summary>
    private volatile Func<HttpResponseMessage>? noticesAnswer;
    private volatile bool failAcks;
    /// <summary>What state.json said when the runner acknowledged notices.</summary>
    private volatile RunnerState? stateAtAck;
    private bool askerJoined;

    private string Prompt(int turn) => Host.Turns.ToList()[turn].Arguments[1];

    private static int Complete(CliInvocation invocation, Action<string> stdout)
    {
        stdout(ClaudeInit(SessionOf(invocation)));
        stdout(ClaudeResult(SessionOf(invocation)));
        return 0;
    }

    private void TurnsSucceed() => Host.Turn = (invocation, stdout, _, _) => Task.FromResult(Complete(invocation, stdout));

    private Task TurnsDoneAsync(int count) => Eventually(() => Host.Turns.Count == count
        && files.ReadState() is { TurnInProgress: false, State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, $"{count} turns done");

    private async Task<MessageDto> AskAsync(string body = "which port?")
    {
        if (!askerJoined)
        {
            await h.JoinAsync("tester");
            askerJoined = true;
        }
        using var asker = Api("tester");
        return await asker.SendAsync(projectId, new SendMessageRequest { To = [Spec.Name], Type = MessageType.Question, Body = body },
            TestContext.Current.CancellationToken);
    }

    private async Task AnswerInPlaceAsync(MessageDto question, string answer = "5199")
    {
        var res = await h.RunAsync("answer", question.Id, answer);
        Assert.True(res.ExitCode == 0, res.Error);
    }

    private static void AssertTold(string prompt, MessageDto question, string answer = "5199")
    {
        Assert.Contains(Prompts.NoticesLine, prompt, StringComparison.Ordinal);
        Assert.Contains($$"""{"question":"{{question.Id}}","thread":"{{question.Thread}}","body":"The human answered in your place. Nothing to do. Answer: \u0022{{answer}}""",
            prompt, StringComparison.Ordinal);
    }

    private static void AssertNotTold(string prompt) => Assert.DoesNotContain("<notices>", prompt, StringComparison.Ordinal);

    [Fact]
    public async Task A_fresh_session_includes_the_brief_and_the_pending_notice_in_the_same_turn()
    {
        TurnsSucceed();
        var question = await AskAsync();
        await AnswerInPlaceAsync(question);
        await SendAsync("continue here");
        Start(spec: Spec with { NewSession = true });
        await TurnsDoneAsync(1);

        var prompt = Prompt(0);
        Assert.Contains("Session brief", prompt, StringComparison.Ordinal);
        AssertTold(prompt, question);
        Assert.Contains("continue here", prompt, StringComparison.Ordinal);
        Assert.True(Encoding.UTF8.GetByteCount(prompt) <= Prompts.MaxPromptBytes);
    }

    [Fact]
    public async Task An_answer_in_place_starts_no_turn_and_the_next_turn_tells_it_once()
    {
        TurnsSucceed();
        Start();
        await WaitingAsync();
        var question = await AskAsync();
        await TurnsDoneAsync(1);
        AssertNotTold(Prompt(0));

        await AnswerInPlaceAsync(question);
        await Task.Delay(1500, TestContext.Current.CancellationToken); // more than one whole wait call
        Assert.Single(Host.Turns);

        await SendAsync("go on");
        await TurnsDoneAsync(2);
        AssertTold(Prompt(1), question);
        await SendAsync("and on");
        await TurnsDoneAsync(3);
        AssertNotTold(Prompt(2));
    }

    [Fact]
    public async Task A_failed_turn_does_not_count_as_told()
    {
        Host.Turn = (invocation, stdout, _, _) => Task.FromResult(Host.Turns.Count == 1 ? 1 : Complete(invocation, stdout));
        var question = await AskAsync();
        await AnswerInPlaceAsync(question);
        Start();
        await WaitingAsync();

        await SendAsync("go on");
        await TurnsDoneAsync(2);

        AssertTold(Prompt(0), question);
        AssertTold(Prompt(1), question);
        await SendAsync("and on");
        await TurnsDoneAsync(3);
        AssertNotTold(Prompt(2));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_notice_survives_a_turn_cut_by_a_stop_or_a_crash_of_the_runner(bool crash)
    {
        Host.Turn = async (invocation, stdout, _, ct) =>
        {
            if (Host.Turns.Count == 1)
            {
                stdout(ClaudeInit(SessionOf(invocation)));
                await Task.Delay(Timeout.Infinite, ct);
            }
            return Complete(invocation, stdout);
        };
        var question = await AskAsync();
        await AnswerInPlaceAsync(question);
        Start();
        await WaitingAsync();
        await SendAsync("go on");
        await Eventually(() => Host.Turns.Count == 1, "turn running");

        if (crash)
        {
            await ShutDownAsync();
        }
        else
        {
            files.RequestStop(new StopRequest(true, DateTimeOffset.UtcNow));
            await run!.WaitAsync(TimeSpan.FromSeconds(10));
        }
        Start();
        await SendAsync("again");
        await Eventually(() => Host.Turns.Count >= 2, "a turn after the restart");

        AssertTold(Prompt(0), question);
        AssertTold(Prompt(1), question);
    }

    [Fact]
    public async Task Notices_count_in_the_size_of_the_prompt()
    {
        TurnsSucceed();
        for (var i = 0; i < 12; i++)
        {
            await AnswerInPlaceAsync(await AskAsync(new string('q', 300)), new string('a', 1000));
        }
        // One batch: the two fit together only without the notices.
        await SendAsync("one " + new string('x', 45 * 1024));
        await SendAsync("two " + new string('x', 45 * 1024));
        Start();
        await TurnsDoneAsync(2);

        Assert.All([Prompt(0), Prompt(1)], p => Assert.InRange(Encoding.UTF8.GetByteCount(p), 45 * 1024, Prompts.MaxPromptBytes));
        Assert.Contains("one x", Prompt(0), StringComparison.Ordinal);
        Assert.Contains("two x", Prompt(1), StringComparison.Ordinal);
        Assert.All([Prompt(0), Prompt(1)], p => Assert.DoesNotContain(Prompts.TruncatedLine, p, StringComparison.Ordinal));
        // More notices than one turn takes: the rest comes with the next.
        Assert.Contains("<notices>", Prompt(0), StringComparison.Ordinal);
        Assert.Contains("<notices>", Prompt(1), StringComparison.Ordinal);
    }

    public static TheoryData<string> Failures => ["not found", "error", "unreachable", "not json"];

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task Without_an_answer_about_notices_the_turn_goes_on(string failure)
    {
        TurnsSucceed();
        noticesAnswer = () => failure switch
        {
            // A server before 2.2 takes "notices" for the id of a message.
            "not found" => new(HttpStatusCode.NotFound) { Content = new StringContent("""{"code":"message_not_found","message":"Message 'notices' not found."}""", Encoding.UTF8, "application/json") },
            "error" => new(HttpStatusCode.InternalServerError),
            "not json" => new(HttpStatusCode.OK) { Content = new StringContent("<html>", Encoding.UTF8, "text/html") },
            _ => throw new HttpRequestException("transient failure"),
        };
        var question = await AskAsync();
        await AnswerInPlaceAsync(question);
        Start();
        await WaitingAsync();

        await SendAsync("go on");
        await TurnsDoneAsync(1);
        AssertNotTold(Prompt(0));
        Assert.Equal((0, null), (State.ConsecutiveFailures, State.LastError));

        noticesAnswer = null;
        await SendAsync("and on");
        await TurnsDoneAsync(2);
        AssertTold(Prompt(1), question);
    }

    [Fact]
    public async Task A_failed_acknowledgement_only_tells_it_again()
    {
        TurnsSucceed();
        failAcks = true;
        var question = await AskAsync();
        await AnswerInPlaceAsync(question);
        Start();
        await WaitingAsync();

        await SendAsync("go on");
        await TurnsDoneAsync(1);
        Assert.Equal((0, null, TurnOutcome.Ok), (State.ConsecutiveFailures, State.LastError, State.LastTurn!.Outcome));
        failAcks = false;
        await SendAsync("and on");
        await TurnsDoneAsync(2);

        AssertTold(Prompt(0), question);
        AssertTold(Prompt(1), question);
    }

    /// <summary>A crash during a slow acknowledgement must not make the next start recover a turn that ended well.</summary>
    [Fact]
    public async Task The_finished_turn_is_saved_before_its_notices_are_acknowledged()
    {
        TurnsSucceed();
        await AnswerInPlaceAsync(await AskAsync());
        Start();
        await WaitingAsync();

        await SendAsync("go on");
        await TurnsDoneAsync(1);

        Assert.NotNull(stateAtAck);
        Assert.False(stateAtAck.TurnInProgress);
        Assert.Empty(stateAtAck.PendingMessages);
    }

    protected override HttpMessageHandler Through(HttpMessageHandler server) => new Faults(this, server);

    private sealed class Faults(TurnNoticesTests test, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (test.noticesAnswer is { } answer && path.EndsWith("/messages/notices", StringComparison.Ordinal))
            {
                return Task.FromResult(answer());
            }
            if (path.EndsWith("/messages/ack", StringComparison.Ordinal))
            {
                test.stateAtAck = test.State;
                if (test.failAcks)
                {
                    throw new HttpRequestException("transient failure");
                }
            }
            return base.SendAsync(request, ct);
        }
    }
}
