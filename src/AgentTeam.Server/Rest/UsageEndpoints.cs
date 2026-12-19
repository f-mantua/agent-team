using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Builder;
using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Server.Auth;

namespace AgentTeam.Server.Rest;

public static class UsageEndpoints
{
    public static void MapAuthenticated(RouteGroupBuilder project)
    {
        const string prefix = "/agents/{name}/attempts/{id}";
        project.MapPost(prefix + "/start", (string name, string id, AttemptStart request, HttpContext http, TeamCore core, CancellationToken ct) =>
            core.Usage.StartAsync(http.Caller(), name, id, request, ct));
        project.MapPost(prefix + "/finish", (string name, string id, AttemptFinish request, HttpContext http, TeamCore core, CancellationToken ct) =>
            core.Usage.FinishAsync(http.Caller(), name, id, request, ct));
        project.MapDelete("/usage/claude-limit", async (HttpContext http, TeamCore core, CancellationToken ct) =>
        {
            await core.Usage.ClearLimitAsync(http.Caller(), ct);
            return Results.NoContent();
        });
        project.MapGet("/usage", (HttpContext http, TeamCore core, CancellationToken ct) =>
            core.Usage.GetAsync(http.Caller(), ct)).AllowBoardLink();
    }
}
