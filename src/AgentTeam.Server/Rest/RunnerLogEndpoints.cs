using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Server.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AgentTeam.Server.Rest;

/// <summary>007 contracts/rest-api.md "Runner log": upload by the agent's runner, read by the human, the board link and the agent.</summary>
public static class RunnerLogEndpoints
{
    public static void MapAuthenticated(RouteGroupBuilder project)
    {
        project.MapPost("/agents/{name}/runner-log", async (string name, RunnerLogUploadRequest request, HttpContext http, TeamCore core,
            CancellationToken ct) =>
            TypedResults.Accepted((string?)null, await core.RunnerLog.UploadAsync(http.Caller(), name, request, ct)));
        project.MapGet("/agents/{name}/runner-log", (string name, long? after, int? limit, HttpContext http, TeamCore core, CancellationToken ct) =>
            core.RunnerLog.GetLogAsync(http.Caller(), name, after ?? 0, limit, ct)).AllowBoardLink();
        project.MapGet("/agents/{name}/runner-turns", (string name, HttpContext http, TeamCore core, CancellationToken ct) =>
            core.RunnerLog.GetTurnsAsync(http.Caller(), name, ct)).AllowBoardLink();
    }
}
