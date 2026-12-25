using AgentTeam.Server.Auth;
using System.Text.Json;
using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Core.Domain;
using AgentTeam.Core.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;

namespace AgentTeam.Server.Rest;

public static class EventsEndpoints
{
    public static void MapAuthenticated(RouteGroupBuilder project)
    {
        project.MapGet("/events", (string projectId, string? after, int? limit, TeamCore core) =>
            core.Events.ListAsync(projectId, after, limit ?? 100));

        // Live view (team watch): SSE with id = event id, resumed with Last-Event-ID or ?after=.
        // 007: include=runner also delivers the transient runner.log / runner.turn events (human or board link only).
        project.MapGet("/events/stream", async (string projectId, string? team, string? agent, string? thread, string? type, string? after,
            string? include, HttpContext http, TeamCore core, IHostApplicationLifetime lifetime) =>
        {
            var includeRunner = (include ?? "").Split(',', StringSplitOptions.TrimEntries).Contains("runner", StringComparer.OrdinalIgnoreCase);
            if (includeRunner && !http.Caller().IsHuman)
            {
                throw TeamException.Of(ErrorCodes.HumanOnly, "Only the human can follow the runner log of an agent.");
            }
            var lastEventId = http.Request.Headers["Last-Event-ID"].ToString();
            var cursor = string.IsNullOrEmpty(lastEventId) ? after : lastEventId;
            var filter = new EventFilter(projectId, team, agent, thread, type, includeRunner);

            var bearer = http.Bearer()!;
            await core.Sessions.DuringAsync(projectId, bearer, true, http.RequestAborted, async active =>
            {
                http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
                http.Response.ContentType = "text/event-stream";
                http.Response.Headers.CacheControl = "no-cache";
                await http.Response.Body.FlushAsync(active);

                using var linked = CancellationTokenSource.CreateLinkedTokenSource(active, lifetime.ApplicationStopping);
                try
                {
                    await foreach (var e in core.Events.StreamAsync(filter, cursor, linked.Token))
                    {
                        var json = JsonSerializer.Serialize(e, TeamJson.Options);
                        // A transient event has no place in the log: no id, so it never becomes a resume point.
                        var id = EventService.IsTransient(e.Kind) ? "" : $"id: {e.Id}\n";
                        await core.Sessions.RequireActiveAsync(projectId, bearer, linked.Token);
                        await http.Response.WriteAsync($"{id}event: {e.Kind}\ndata: {json}\n\n", active);
                        await http.Response.Body.FlushAsync(active);
                    }
                }
                catch (OperationCanceledException) when (linked.IsCancellationRequested)
                {
                    // The client closed the stream.
                }
                return true;
            });
        }).AllowBoardLink();
    }
}
