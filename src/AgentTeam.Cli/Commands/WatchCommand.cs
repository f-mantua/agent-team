using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using AgentTeam.Cli.Output;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>
/// `team watch` (R5): the project's events in real time over SSE. If the connection drops it reconnects
/// with Last-Event-ID (no event lost or repeated). Stops with Ctrl+C.
/// </summary>
public static class WatchCommand
{
    public static Command Build(CommandFactory f)
    {
        var team = new Option<string?>("--team") { Description = "Only events of this team" };
        var agent = new Option<string?>("--agent") { Description = "Only events of this agent" };
        var thread = new Option<string?>("--thread") { Description = "Only messages of this thread" };
        var type = new Option<string?>("--type") { Description = "Only this message or event type" };
        var command = f.Create("watch", "Show everything happening in the project in real time (Ctrl+C to exit)", async (ctx, ct) =>
        {
            var query = Query(("team", ctx.Parse.GetValue(team)), ("agent", ctx.Parse.GetValue(agent)),
                ("thread", ctx.Parse.GetValue(thread)), ("type", ctx.Parse.GetValue(type)));
            var (api, project) = await ctx.AuthenticatedAsync(ct, streaming: true);
            using var _ = api;

            string? last = null;
            var everConnected = false;
            while (true)
            {
                try
                {
                    await foreach (var e in api.StreamEventsAsync(project.Id, query, last, () => everConnected = true, ct))
                    {
                        last = e.Id;
                        Print(ctx.Printer, e);
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return 0;
                }
                catch (CliException ex) when (ex.Code == ErrorCodes.ServerUnreachable && everConnected)
                {
                    ctx.Env.Error.WriteLine($"watch: connection lost ({ex.Message}); reconnecting…");
                }
                try
                {
                    await Task.Delay(ctx.Env.PollInterval, ctx.Env.Time, ct);
                }
                catch (OperationCanceledException)
                {
                    return 0;
                }
            }
        });
        command.Add(team);
        command.Add(agent);
        command.Add(thread);
        command.Add(type);
        return command;
    }

    /// <summary>One line per event; messages in inbox format. With --json, one JSON line per event.</summary>
    public static void Print(Printer printer, EventDto e)
    {
        if (printer.IsJson)
        {
            printer.Line(JsonSerializer.Serialize(e, TeamJson.Options));
        }
        else if (e.Message is { } message)
        {
            printer.Line(Printer.Format(message).TrimEnd('\n'));
        }
        else
        {
            var at = e.At.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            var subject = e.SubjectId is null ? "" : $"  {e.SubjectId}";
            var data = e.Data is null ? "" : $"  {e.Data.ToJsonString(TeamJson.Options)}";
            printer.Line($"{at}  {e.Kind}  {e.Actor}{subject}{data}");
        }
    }

    private static string Query(params (string Name, string? Value)[] values)
    {
        var parts = values.Where(v => !string.IsNullOrWhiteSpace(v.Value)).Select(v => $"{v.Name}={Uri.EscapeDataString(v.Value!)}").ToList();
        return parts.Count == 0 ? "" : "?" + string.Join("&", parts);
    }
}
