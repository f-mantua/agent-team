using System.Collections.Concurrent;
using Microsoft.Extensions.Time.Testing;

namespace AgentTeam.Cli.Tests;

/// <summary>The fake clock, with the one-time waits (Task.Delay) started on it so far.</summary>
sealed class RecordingClock(DateTimeOffset start) : FakeTimeProvider(start)
{
    public ConcurrentQueue<TimeSpan> Delays { get; } = new();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = base.CreateTimer(callback, state, dueTime, period);
        if (period == Timeout.InfiniteTimeSpan)
        {
            Delays.Enqueue(dueTime); // after the timer exists: from here on an advance reaches it
        }
        return timer;
    }
}
