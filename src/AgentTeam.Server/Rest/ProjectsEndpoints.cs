using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Server.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AgentTeam.Server.Rest;

public static class ProjectsEndpoints
{
    /// <summary>Endpoints without authentication (loopback only in v1).</summary>
    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapPost(Routes.Projects, async (InitProjectRequest request, TeamCore core, CancellationToken ct) =>
        {
            var res = await core.Projects.InitAsync(request, ct);
            return TypedResults.Created(Routes.Fill(Routes.Project, ("projectId", res.Project.Id)), res);
        });
        app.MapGet(Routes.Projects, (TeamCore core, CancellationToken ct) => core.Projects.ListAsync(ct));
    }

    /// <summary>Endpoints under /projects/{projectId}, already authenticated.</summary>
    public static void MapAuthenticated(RouteGroupBuilder project)
    {
        project.MapGet("", (string projectId, TeamCore core, CancellationToken ct) => core.Projects.GetAsync(projectId, ct));
        project.MapPatch("/board", (BoardConfigDto board, HttpContext http, TeamCore core, CancellationToken ct) =>
            core.Projects.UpdateBoardAsync(http.Caller(), board, ct));
    }
}
