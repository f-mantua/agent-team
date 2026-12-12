using System.CommandLine;
using AgentTeam.Contracts;
using AgentTeam.Cli.Client;

namespace AgentTeam.Cli.Commands;

/// <summary>
/// `team wait` (R4): repeated long-polls on GET inbox/wait until the total timeout.
/// A message arrives → prints it and exits 0; timeout → exit 10. Never an implicit ack.
/// `--until-message` (T-15): no timeout, so an interactive agent is never woken for nothing; exits 0 with messages, or
/// with a real error (unauthorized, server gone past <see cref="CliEnvironment.ServerGoneLimit"/>, Ctrl+C).
/// </summary>
public static class WaitCommand
{
    /// <summary>Duration of the next long-poll in seconds; 0 = time is up.</summary>
    public static int NextPollSeconds(TimeSpan remaining, TimeSpan maxPerCall) =>
        Math.Min((int)Math.Round(remaining.TotalSeconds, MidpointRounding.AwayFromZero), Math.Max(1, (int)maxPerCall.TotalSeconds));

    public static Command Build(CommandFactory f)
    {
        var timeout = new Option<int>("--timeout") { Description = "Total seconds to wait (default 600)", DefaultValueFactory = _ => 600 };
        var untilMessage = new Option<bool>("--until-message", "--forever")
        {
            Description = "Wait with no timeout until a message arrives (never exits 10); retries an unreachable server for 2 minutes",
        };
        var command = f.Create("wait", "Wait for new messages (run it in the background); exits 0 when one arrives, 10 on timeout; --until-message: no timeout", async (ctx, ct) =>
        {
            if (ctx.Parse.GetValue(untilMessage))
            {
                if (ctx.Parse.GetResult(timeout) is { Implicit: false })
                {
                    throw new CliException(ErrorCodes.ValidationError, "--until-message waits with no timeout: drop --timeout.",
                        new() { ["field"] = "timeout" });
                }
                return await UntilMessageAsync(ctx, ct);
            }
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
        command.Add(untilMessage);
        return command;
    }

    static async Task<int> UntilMessageAsync(CommandContext ctx, CancellationToken ct)
    {
        var time = ctx.Env.Time;
        long? goneSince = null;
        // A restart of the server is not a reason to wake the agent; a server gone for good is (pr-t15 review 2: the
        // window covers authentication too, client timeouts and gateway errors).
        async Task RideOutAsync(CliException ex)
        {
            goneSince ??= time.GetTimestamp();
            if (time.GetElapsedTime(goneSince.Value) >= ctx.Env.ServerGoneLimit)
            {
                throw ex.Code == ErrorCodes.ServerUnreachable
                    ? ex
                    : new CliException(ErrorCodes.ServerUnreachable, $"Server unreachable at {ctx.ServerUrl} ({ex.Message}). {TeamApiClient.StartHint}");
            }
            await Task.Delay(ctx.Env.PollInterval, time, ct);
        }

        TeamApiClient? api = null;
        ProjectRef? project = null;
        while (api is null)
        {
            try
            {
                (api, project) = await ctx.AuthenticatedAsync(ct);
            }
            catch (CliException ex) when (Transient(ex))
            {
                await RideOutAsync(ex);
            }
        }
        using (api)
        {
            var poll = Math.Max(1, (int)ctx.Env.MaxWaitPerCall.TotalSeconds);
            while (true)
            {
                try
                {
                    var started = time.GetTimestamp();
                    if (await api.WaitAsync(project!.Id, poll, ct) is { Count: > 0 } messages)
                    {
                        ctx.Printer.Messages(messages, "");
                        return 0;
                    }
                    goneSince = null;
                    // pr-t15 review 3: an empty answer that came back at once must not make a busy loop.
                    if (time.GetElapsedTime(started) < TimeSpan.FromSeconds(1))
                    {
                        await Task.Delay(ctx.Env.PollInterval, time, ct);
                    }
                }
                catch (CliException ex) when (Transient(ex))
                {
                    await RideOutAsync(ex);
                }
            }
        }
    }

    /// <summary>Unreachable (refused, client timeout) or a gateway in front of a restarting server (502/503/504).</summary>
    static bool Transient(CliException ex) =>
        ex.Code == ErrorCodes.ServerUnreachable
        || ex.Details?["status"]?.GetValue<int>() is 502 or 503 or 504;
}
