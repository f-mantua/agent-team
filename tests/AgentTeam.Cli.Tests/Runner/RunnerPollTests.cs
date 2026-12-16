using AgentTeam.Cli.Runner;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>
/// The runner's one wait loop (T-17): the delay, the attach yield and the session lock wait. Order per check: done,
/// then a stop request, then the time limit, so a stop always wins over a limit that has passed (human in command).
/// </summary>
public class RunnerPollTests
{
    static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(5);

    /// <summary>A clock whose timestamps jump by <see cref="Offset"/>; timers stay real.</summary>
    sealed class JumpingClock : TimeProvider
    {
        public TimeSpan Offset { get; set; }
        // Base frequency (Stopwatch units), so the offset is converted to the same units.
        public override long GetTimestamp() =>
            System.GetTimestamp() + (long)(Offset.TotalSeconds * TimestampFrequency);
    }

    [Fact]
    public async Task A_stop_request_wins_over_a_time_limit_that_has_passed()
    {
        var clock = new JumpingClock();
        var since = clock.GetTimestamp();
        clock.Offset = TimeSpan.FromHours(1);

        Assert.False(await RunnerPoll.UntilAsync(() => false, () => true, TimeSpan.FromSeconds(1), since, Poll, clock,
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Done_wins_over_a_stop_request()
    {
        var clock = new JumpingClock();

        Assert.True(await RunnerPoll.UntilAsync(() => true, () => true, TimeSpan.FromSeconds(1), clock.GetTimestamp(), Poll,
            clock, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_time_limit_that_has_passed_without_a_stop_is_true()
    {
        var clock = new JumpingClock();
        var since = clock.GetTimestamp();
        clock.Offset = TimeSpan.FromHours(1);

        Assert.True(await RunnerPoll.UntilAsync(() => false, () => false, TimeSpan.FromSeconds(1), since, Poll, clock,
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Without_a_limit_it_polls_until_done_or_stop()
    {
        var clock = new JumpingClock();
        var checks = 0;

        Assert.True(await RunnerPoll.UntilAsync(() => ++checks == 3, () => false, null, clock.GetTimestamp(), Poll, clock,
            TestContext.Current.CancellationToken));
        Assert.Equal(3, checks);

        var stops = 0;
        Assert.False(await RunnerPoll.UntilAsync(() => false, () => ++stops == 2, null, clock.GetTimestamp(), Poll, clock,
            TestContext.Current.CancellationToken));
    }
}
