using Microsoft.Extensions.Time.Testing;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>
/// A clock that moves only when the test says so, and that knows who sleeps on it: a test waits until the runner sleeps for
/// exactly the time it expects, then moves the clock. Nothing depends on how fast the machine is.
/// </summary>
public sealed class SteppedClock() : FakeTimeProvider(new DateTimeOffset(2030, 1, 1, 10, 0, 0, TimeSpan.Zero))
{
    /// <summary>
    /// For the runner's periodic checks, so that they do not cut a wait into pieces: a wait is then one sleep of its whole
    /// length. Longer than any wait under test.
    /// </summary>
    public static readonly TimeSpan Never = TimeSpan.FromDays(10);

    private readonly Lock gate = new();
    private readonly List<Sleep> sleeping = [];
    private TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Returns once somebody sleeps for exactly <paramref name="length"/>; fails the test if nobody does.</summary>
    public async Task SleepsAsync(TimeSpan length)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            Task next;
            lock (gate)
            {
                if (sleeping.Exists(s => s.Length == length))
                {
                    return;
                }
                next = changed.Task;
            }
            try
            {
                await next.WaitAsync(limit.Token);
            }
            catch (OperationCanceledException)
            {
                Assert.Fail($"nobody sleeps for {length}; asleep: {Asleep()}");
            }
        }
    }

    /// <summary>
    /// The runner sleeps for exactly <paramref name="length"/>: still asleep just before the end, awake at the end.
    /// </summary>
    public async Task SleepThroughAsync(TimeSpan length)
    {
        await SleepsAsync(length);
        // These very sleeps: the runner may already be in its next one, of the same length, when the clock stops.
        var watched = SleepsOf(length);
        Advance(length - TimeSpan.FromMilliseconds(1));
        Assert.True(watched.TrueForAll(IsAsleep), $"woke up before {length}");
        Advance(TimeSpan.FromMilliseconds(1));
        Assert.False(watched.Exists(IsAsleep), $"still asleep after {length}");
    }

    private List<Sleep> SleepsOf(TimeSpan length)
    {
        lock (gate)
        {
            return sleeping.FindAll(s => s.Length == length);
        }
    }

    private bool IsAsleep(Sleep sleep)
    {
        lock (gate)
        {
            return sleeping.Contains(sleep);
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var sleep = new Sleep(this, dueTime);
        sleep.Timer = base.CreateTimer(s =>
        {
            Remove(sleep);
            callback(s);
        }, state, dueTime, period);
        TaskCompletionSource before;
        lock (gate)
        {
            // Listed only once it is armed: a test that sees it may move the clock at once.
            if (!sleep.Over)
            {
                sleeping.Add(sleep);
            }
            before = changed;
            changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        before.SetResult();
        return sleep;
    }

    private void Remove(Sleep sleep)
    {
        lock (gate)
        {
            sleep.Over = true;
            sleeping.Remove(sleep);
        }
    }

    private string Asleep()
    {
        lock (gate)
        {
            return string.Join(", ", sleeping.Select(s => s.Length));
        }
    }

    private sealed class Sleep(SteppedClock clock, TimeSpan length) : ITimer
    {
        public TimeSpan Length { get; } = length;
        public ITimer? Timer { get; set; }
        public bool Over { get; set; }

        public bool Change(TimeSpan dueTime, TimeSpan period) => Timer!.Change(dueTime, period);

        public void Dispose()
        {
            clock.Remove(this);
            Timer?.Dispose();
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
