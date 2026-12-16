namespace AgentTeam.Cli.Runner;

/// <summary>The runner's one wait loop (T-17): the delay, the attach yield and the session lock wait.</summary>
public static class RunnerPoll
{
    /// <summary>
    /// Checks every <paramref name="poll"/>, in this order: <paramref name="done"/> (true), <paramref name="stop"/>
    /// (false), then, with a <paramref name="limit"/>, whether it has passed since <paramref name="since"/> (true).
    /// A stop request therefore wins over a limit that has passed: human in command.
    /// </summary>
    public static async Task<bool> UntilAsync(Func<bool> done, Func<bool> stop, TimeSpan? limit, long since, TimeSpan poll,
        TimeProvider time, CancellationToken ct)
    {
        while (true)
        {
            if (done())
            {
                return true;
            }
            if (stop())
            {
                return false;
            }
            var left = limit is { } l ? l - time.GetElapsedTime(since) : poll;
            if (left <= TimeSpan.Zero)
            {
                return true;
            }
            await Task.Delay(left < poll ? left : poll, time, ct);
        }
    }
}
