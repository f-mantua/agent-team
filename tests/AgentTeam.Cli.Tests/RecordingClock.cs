using System.Threading.Channels;
using System.Collections.Concurrent;
using Microsoft.Extensions.Time.Testing;

namespace AgentTeam.Cli.Tests;

/// <summary>The fake clock, with the one-time waits (Task.Delay) started on it so far.</summary>
sealed class RecordingClock(DateTimeOffset start) : FakeTimeProvider(start)
{
    public ConcurrentQueue<TimeSpan> Delays { get; } = new();

    readonly Channel<TimeSpan> scheduled = Channel.CreateUnbounded<TimeSpan>();

    public async Task WaitForPollAsync(TimeSpan poll, Task decision)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        while (true)
        {
            var next = scheduled.Reader.ReadAsync(limit.Token).AsTask();
            await Task.WhenAny(next, decision);
            Assert.False(decision.IsCompleted, "Decision completed before the permission deadline.");
            if (await next == poll) return;
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = base.CreateTimer(callback, state, dueTime, period);
        if (period == Timeout.InfiniteTimeSpan)
        {
            scheduled.Writer.TryWrite(dueTime);
            Delays.Enqueue(dueTime); // after the timer exists: from here on an advance reaches it
        }
        return timer;
    }
}
