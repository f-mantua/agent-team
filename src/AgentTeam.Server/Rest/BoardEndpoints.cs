using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Server.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AgentTeam.Server.Rest;

/// <summary>Human-only web board endpoints (specs/002-web-board/contracts/rest-api.md).</summary>
public static class BoardEndpoints
{
    public static void MapAuthenticated(RouteGroupBuilder project)
    {
        project.MapPost("/board/access", async (HttpContext http, TeamCore core, CancellationToken ct) =>
        {
            var serverUrl = $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}";
            return TypedResults.Created((string?)null, await core.Board.CreateAccessAsync(http.Caller(), serverUrl, ct));
        });
        project.MapDelete("/board/access", async (HttpContext http, TeamCore core, CancellationToken ct) =>
        {
            await core.Board.RevokeAccessAsync(http.Caller(), ct);
            return TypedResults.NoContent();
        });
        project.MapGet("/board/view", (HttpContext http, TeamCore core, CancellationToken ct) =>
            core.Board.GetViewAsync(http.Caller(), ct));
    }
}
