using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Server.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AgentTeam.Server.Rest;

public static class ProjectsEndpoints
{
    /// <summary>Instance administrator endpoints.</summary>
    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapPost(NetworkRoutes.AdminRenew, (HttpContext http, TeamCore core, ServerOptions options, CancellationToken ct) =>
            core.Sessions.RenewAsync(null, http.Bearer(), ct, token => AdminBootstrap.PersistRenewal(options, token)));
        app.MapPost(Routes.Projects, async (HttpContext http, InitProjectRequest request, TeamCore core, CancellationToken ct) =>
        {
            await core.Admission.RequireAdminAsync(http.Bearer(), ct);
            var res = await core.Projects.InitAsync(request, ct);
            return TypedResults.Created(Routes.Fill(Routes.Project, ("projectId", res.Project.Id)), res);
        });
        app.MapGet(Routes.Projects, async (HttpContext http, TeamCore core, CancellationToken ct) =>
        {
            await core.Admission.RequireAdminAsync(http.Bearer(), ct);
            return await core.Projects.ListAsync(ct);
        });
    }

    /// <summary>Endpoints under /projects/{projectId}, already authenticated.</summary>
    public static void MapAuthenticated(RouteGroupBuilder project)
    {
        project.MapGet("", (string projectId, TeamCore core, CancellationToken ct) => core.Projects.GetAsync(projectId, ct));
        project.MapPatch("/board", (BoardConfigDto board, HttpContext http, TeamCore core, CancellationToken ct) =>
            core.Projects.UpdateBoardAsync(http.Caller(), board, ct));
    }
}
