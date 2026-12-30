using AgentTeam.Cli.Client;
using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;
using static AgentTeam.Cli.Tests.Runner.SessionOutput;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>
/// When the runner tries again, and after exactly how long: failed turns, the hourly limit, usage holds, an unreachable
/// server (contracts/runner.md). Records today's behaviour with the spec's own waits, on a controlled clock.
/// </summary>
public sealed class RunnerRetryDecisionTests : RunnerScenario
{
    private static readonly TimeSpan HalfMinute = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan TwoMinutes = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan EightMinutes = TimeSpan.FromMinutes(8);

    private volatile bool serverDown;

    public RunnerRetryDecisionTests()
        : base(new ClaudeAdapter(), new AgentSpec { Name = "be-dev", Role = "dev", Cli = "claude", Workdir = "/work/shop" }) => Clock = new SteppedClock();

    // ---- failed turns ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Failed_turns_wait_thirty_seconds_then_two_minutes_and_the_third_failure_stops_the_runner()
    {
        TurnsEnd("fail", "fail", "fail");
        Start(Stepped);
        await SendAsync("please build");

        await Clock!.SleepThroughAsync(HalfMinute);
        await Clock.SleepThroughAsync(TwoMinutes);

        Assert.Equal(RunnerExit.Failed, await run!.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal((3, RunnerStatus.Failed, 3), (Host.Turns.Count, State.State, State.ConsecutiveFailures));
        Assert.Contains("Runner of be-dev stopped (failed) after 3 failed turn(s). Last error: ", await ToHumanAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_more_failures_allowed_the_last_wait_repeats()
    {
        TurnsEnd("fail", "fail", "fail", "fail", "ok");
        Start(Stepped with { MaxConsecutiveFailures = 5 });
        await SendAsync("please build");

        await Clock!.SleepThroughAsync(HalfMinute);
        await Clock.SleepThroughAsync(TwoMinutes);
        await Clock.SleepThroughAsync(TwoMinutes);
        await Clock.SleepThroughAsync(TwoMinutes);

        await TurnsOverAsync(5);
        Assert.Equal(0, State.ConsecutiveFailures);
    }

    [Fact]
    public async Task A_good_turn_makes_the_next_failure_a_first_one_again()
    {
        TurnsEnd("fail", "ok", "fail", "ok");
        Start(Stepped);
        await SendAsync("please build");
        await Clock!.SleepThroughAsync(HalfMinute);
        await TurnsOverAsync(2);

        await SendAsync("and test");

        await Clock.SleepThroughAsync(HalfMinute);
        await TurnsOverAsync(4);
    }

    /// <summary>
    /// The human took over: the failures are forgotten and the message is not retried. It stays pending for the next start; the
    /// next turn of this runner has only what is new.
    /// </summary>
    [Fact]
    public async Task An_interrupted_retry_forgets_the_failures_and_leaves_its_message_pending()
    {
        TurnsEnd("fail", "block", "ok");
        Start(Stepped);
        await SendAsync("please build");
        await Clock!.SleepThroughAsync(HalfMinute);
        await Eventually(() => Host.Turns.Count == 2, "retry running");
        var message = Assert.Single(State.PendingMessages);

        files.RequestInterrupt(new InterruptRequest("attach", Clock.GetUtcNow()));
        Clock.Advance(SteppedClock.Never);
        await TurnsOverAsync(2);

        Assert.Equal((TurnOutcome.Interrupted, 0), (State.LastTurn!.Outcome, State.ConsecutiveFailures));
        await SendAsync("and test");
        await TurnsOverAsync(3);
        Assert.DoesNotContain("please build", Prompt(Host.Turns.Last()), StringComparison.Ordinal);
        Assert.Equal([message], State.PendingMessages);
    }

    // ---- maxTurnsPerHour ------------------------------------------------------------------------------------------

    [Fact]
    public async Task At_the_hourly_limit_the_runner_pauses_until_the_oldest_start_is_an_hour_old()
    {
        TurnsEnd("ok after 10 minutes", "ok");
        Start(Stepped, Spec with { MaxTurnsPerHour = 1 });
        await SendAsync("please build");
        await TurnsOverAsync(1);

        await SendAsync("and test");

        await Clock!.SleepsAsync(TimeSpan.FromMinutes(50));
        Assert.Equal(RunnerStatus.Paused, State.State);
        Assert.Contains("1 turns in the last 60 minutes (maxTurnsPerHour). It resumes by itself at 11:00:00 UTC", await ToHumanAsync(), StringComparison.Ordinal);
        await Clock.SleepThroughAsync(TimeSpan.FromMinutes(50));
        await TurnsOverAsync(2);
    }

    [Fact]
    public async Task Retries_of_a_failed_turn_count_towards_the_hourly_limit()
    {
        TurnsEnd("fail", "fail", "ok");
        Start(Stepped, Spec with { MaxTurnsPerHour = 2 });
        await SendAsync("please build");

        await Clock!.SleepThroughAsync(HalfMinute);
        await Clock.SleepThroughAsync(TwoMinutes);
        await Clock.SleepThroughAsync(TimeSpan.FromHours(1) - HalfMinute - TwoMinutes);

        await TurnsOverAsync(3);
    }

    [Fact]
    public async Task A_restart_does_not_give_new_turns()
    {
        TurnsEnd("ok", "ok");
        Start(Stepped, Spec with { MaxTurnsPerHour = 1 });
        await SendAsync("please build");
        await TurnsOverAsync(1);
        await ShutDownAsync();
        Clock!.Advance(TimeSpan.FromMinutes(20));

        Start(Stepped, Spec with { MaxTurnsPerHour = 1 });
        await SendAsync("and test");

        await Clock.SleepThroughAsync(TimeSpan.FromMinutes(40));
        await TurnsOverAsync(2);
    }

    // ---- usage holds ----------------------------------------------------------------------------------------------

    /// <summary>The runner asks again when the hold ends, but at least every 30 s: the human may lift it earlier.</summary>
    [Theory]
    [InlineData(null, 30)]
    [InlineData(10, 10)]
    [InlineData(600, 30)]
    public async Task A_held_turn_is_not_started_nor_counted_and_is_asked_for_again(int? holdSeconds, int waitSeconds)
    {
        TurnsEnd("ok");
        DateTimeOffset? until = holdSeconds is { } s ? Clock!.GetUtcNow().AddSeconds(s) : null;
        await h.Store.WriteAsync(async store =>
        {
            await store.Usage.HoldAsync(projectId, Spec.Name, new UsageHold("a daily limit", until));
            return true;
        });
        Start(Stepped);
        await SendAsync("please build");

        await Clock!.SleepsAsync(TimeSpan.FromSeconds(waitSeconds));

        Assert.Equal((RunnerStatus.Paused, "a daily limit", 0), (State.State, State.LastError, State.ConsecutiveFailures));
        Assert.Empty(Host.Turns);
        Assert.Empty(State.TurnStarts);
        await h.Store.WriteAsync(async store =>
        {
            await store.Usage.ClearAsync(projectId, Spec.Name, "a daily limit");
            return true;
        });
        await Clock.SleepThroughAsync(TimeSpan.FromSeconds(waitSeconds));
        await TurnsOverAsync(1);
    }

    [Fact]
    public async Task A_turn_that_hits_the_claude_limit_is_no_failure_and_its_message_runs_again_once_the_limit_is_lifted()
    {
        TurnsEnd("limit", "ok");
        Start(Stepped);
        await SendAsync("please build");

        await Clock!.SleepsAsync(HalfMinute);

        Assert.Equal((RunnerStatus.Paused, 0, true), (State.State, State.ConsecutiveFailures, State.SessionCreated));
        Assert.Single(State.TurnStarts); // it did run: it counts towards the hourly limit
        using (var human = Api("human"))
        {
            await human.ClearClaudeLimitAsync(projectId, TestContext.Current.CancellationToken);
        }
        await Clock.SleepThroughAsync(HalfMinute);
        await TurnsOverAsync(2);
        Assert.Contains("please build", Prompt(Host.Turns.Last()), StringComparison.Ordinal);
        Assert.True(Resumes(Host.Turns.Last()));
    }

    // ---- the server -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_unreachable_server_is_tried_again_after_longer_and_longer_waits_without_end()
    {
        var tries = 0;
        Start(Stepped, connect: _ => Interlocked.Increment(ref tries) <= 5
            ? throw new CliException(ErrorCodes.ServerUnreachable, "no server")
            : Task.FromResult(Api(Spec.Name)));

        foreach (var wait in new[] { HalfMinute, TwoMinutes, EightMinutes, EightMinutes, EightMinutes })
        {
            await Clock!.SleepsAsync(wait);
            Assert.Equal("no server", State.LastError);
            await Clock.SleepThroughAsync(wait);
        }

        await WaitingAsync();
        Assert.Equal((6, null, 0), (tries, State.LastError, State.ConsecutiveFailures));
    }

    [Fact]
    public async Task A_new_outage_starts_again_at_the_shortest_wait()
    {
        TurnsEnd("ok", "ok");
        Start(Stepped);
        await WaitingAsync();
        serverDown = true;
        await SendAsync("please build");
        await Clock!.SleepThroughAsync(HalfMinute);
        await Clock.SleepsAsync(TwoMinutes);
        serverDown = false;
        await Clock.SleepThroughAsync(TwoMinutes);
        await TurnsOverAsync(1);

        serverDown = true;
        await SendAsync("and test");

        await Clock.SleepsAsync(HalfMinute);
        serverDown = false;
        await Clock.SleepThroughAsync(HalfMinute);
        await TurnsOverAsync(2);
    }

    // ---- helpers --------------------------------------------------------------------------------------------------

    /// <summary>How each turn ends, in order; every turn names its session first.</summary>
    private void TurnsEnd(params string[] ends)
    {
        var next = -1;
        Host.Turn = async (invocation, stdout, stderr, ct) =>
        {
            var session = SessionOf(invocation);
            stdout(ClaudeInit(session));
            switch (ends[Interlocked.Increment(ref next)])
            {
                case "fail":
                    stderr("Error: something broke");
                    return 1;
                case "limit":
                    stdout($$"""{"type":"result","subtype":"success","is_error":true,"result":"You've hit your 5-hour limit · resets soon","session_id":"{{session}}"}""");
                    return 1;
                case "block":
                    await Task.Delay(Timeout.Infinite, ct);
                    return 0;
                case "ok after 10 minutes":
                    Clock!.Advance(TimeSpan.FromMinutes(10));
                    break;
            }
            stdout(ClaudeResult(session));
            return 0;
        };
    }

    private Task TurnsOverAsync(int count) => Eventually(() => Host.Turns.Count == count
        && files.ReadState() is { TurnInProgress: false, State: RunnerStatus.Waiting }, $"{count} turns over");

    private static string Prompt(CliInvocation invocation) => invocation.Arguments[1];

    /// <summary>The one message the runner sent to the human.</summary>
    private async Task<string> ToHumanAsync()
    {
        using var human = Api("human");
        return Assert.Single(await human.InboxAsync(projectId, true, 50, TestContext.Current.CancellationToken), m => m.Thread == "runner-be-dev").Body;
    }

    protected override HttpMessageHandler Through(HttpMessageHandler server) => new Outage(this, server);

    private sealed class Outage(RunnerRetryDecisionTests test, HttpMessageHandler server) : DelegatingHandler(server)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            test.serverDown ? throw new HttpRequestException("connection refused") : base.SendAsync(request, ct);
    }
}
