using System.Text.Json;
using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Core.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;

namespace AgentTeam.Server.Rest;

public static class EventsEndpoints
{
    public static void MapAuthenticated(RouteGroupBuilder project)
    {
        project.MapGet("/events", (string projectId, string? after, int? limit, TeamCore core) =>
            core.Events.ListAsync(projectId, after, limit ?? 100));

        // Vista in tempo reale (team watch): SSE con id = id evento, ripresa con Last-Event-ID o ?after=.
        project.MapGet("/events/stream", async (string projectId, string? team, string? agent, string? thread, string? type, string? after,
            HttpContext http, TeamCore core) =>
        {
            var lastEventId = http.Request.Headers["Last-Event-ID"].ToString();
            var cursor = string.IsNullOrEmpty(lastEventId) ? after : lastEventId;
            var filter = new EventFilter(projectId, team, agent, thread, type);

            http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
            http.Response.ContentType = "text/event-stream";
            http.Response.Headers.CacheControl = "no-cache";
            await http.Response.Body.FlushAsync(http.RequestAborted);

            try
            {
                await foreach (var e in core.Events.StreamAsync(filter, cursor, http.RequestAborted))
                {
                    var json = JsonSerializer.Serialize(e, TeamJson.Options);
                    await http.Response.WriteAsync($"id: {e.Id}\nevent: {e.Kind}\ndata: {json}\n\n", http.RequestAborted);
                    await http.Response.Body.FlushAsync(http.RequestAborted);
                }
            }
            catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested)
            {
                // Il client ha chiuso lo stream.
            }
        });
    }
}
