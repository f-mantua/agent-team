using System.CommandLine;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>
/// `team wait` (R4): repeated long-polls on GET inbox/wait until the total timeout.
/// A message arrives → prints it and exits 0; timeout → exit 10. Never an implicit ack.
/// </summary>
public static class WaitCommand
{
    /// <summary>Duration of the next long-poll in seconds; 0 = time is up.</summary>
    public static int NextPollSeconds(TimeSpan remaining, TimeSpan maxPerCall) =>
        Math.Min((int)Math.Round(remaining.TotalSeconds, MidpointRounding.AwayFromZero), Math.Max(1, (int)maxPerCall.TotalSeconds));

    public static Command Build(CommandFactory f)
    {
        var timeout = new Option<int>("--timeout") { Description = "Total seconds to wait (default 600)", DefaultValueFactory = _ => 600 };
        var command = f.Create("wait", "Wait for new messages (run it in the background); exits 0 when one arrives, 10 on timeout", async (ctx, ct) =>
        {
            var seconds = ctx.Parse.GetValue(timeout);
            if (seconds < 1)
            {
                throw new CliException(ErrorCodes.ValidationError, "--timeout must be at least 1 second.", new() { ["field"] = "timeout" });
            }
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var time = ctx.Env.Time;
                // Monotonic clock: a wall-clock adjustment (NTP, WSL resync) must not shorten or extend the wait.
                var start = time.GetTimestamp();
                var total = TimeSpan.FromSeconds(seconds);
                while (NextPollSeconds(total - time.GetElapsedTime(start), ctx.Env.MaxWaitPerCall) is var poll && poll > 0)
                {
                    if (await api.WaitAsync(project.Id, poll, ct) is { Count: > 0 } messages)
                    {
                        ctx.Printer.Messages(messages, "");
                        return 0;
                    }
                }
            }
            throw new CliException(ErrorCodes.WaitTimeout, $"No messages within {seconds} s. Run `team --as {ctx.Agent} wait` again to keep waiting.");
        });
        command.Add(timeout);
        return command;
    }
}
