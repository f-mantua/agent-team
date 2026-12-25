using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Server.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AgentTeam.Server.Rest;

public static class AgentsEndpoints
{
    /// <summary>Invitation or an existing agent credential.</summary>
    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapPost(Routes.Join, (string projectId, JoinRequest request, HttpContext http, TeamCore core, CancellationToken ct) =>
            core.Agents.EnrollAsync(projectId, request, http.Bearer(), ct));
    }

    public static void MapAuthenticated(RouteGroupBuilder project)
    {
        project.MapGet("/sessions", (HttpContext http, TeamCore core, CancellationToken ct) =>
            core.Sessions.ListAsync(http.Caller(), ct));
        project.MapPost("/sessions/renew", (string projectId, HttpContext http, TeamCore core, CancellationToken ct) =>
            core.Sessions.RenewAsync(projectId, http.Bearer(), ct));
        project.MapDelete("/sessions/{sessionId}", async (string sessionId, HttpContext http, TeamCore core, CancellationToken ct) =>
        {
            await core.Sessions.RevokeAsync(http.Caller(), sessionId, ct);
            return TypedResults.NoContent();
        });
        project.MapPost("/invitations", async (InvitationRequest request, HttpContext http, TeamCore core, CancellationToken ct) =>
            TypedResults.Created((string?)null, await core.Admission.InviteAsync(http.Caller(), request, ct)));
        project.MapGet("/agents", (string projectId, string? team, TeamCore core, CancellationToken ct) =>
            core.Agents.ListAsync(projectId, team, ct));
        project.MapGet("/agents/me", (HttpContext http, TeamCore core, CancellationToken ct) =>
            core.Agents.GetMeAsync(http.Caller(), ct));
        project.MapPut("/agents/me/status", (SetStatusRequest request, HttpContext http, TeamCore core, CancellationToken ct) =>
            core.Agents.SetStatusAsync(http.Caller(), request.Status, ct));
        project.MapPost("/agents/me/leave", async (HttpContext http, TeamCore core, CancellationToken ct) =>
        {
            await core.Agents.LeaveAsync(http.Caller(), ct);
            return TypedResults.NoContent();
        });

        project.MapGet("/teams", (string projectId, TeamCore core, CancellationToken ct) => core.Teams.ListAsync(projectId, ct));
        project.MapPut("/teams/{team}/lead", (string team, SetTeamLeadRequest request, HttpContext http, TeamCore core, CancellationToken ct) =>
            core.Teams.SetLeadAsync(http.Caller(), team, request.Lead, ct));
        project.MapPost("/teams", async (string projectId, CreateTeamRequest request, HttpContext http, TeamCore core, CancellationToken ct) =>
        {
            var team = await core.Teams.CreateAsync(http.Caller(), request, ct);
            return TypedResults.Created(Routes.Fill(Routes.Teams, ("projectId", projectId)) + "/" + team.Name, team);
        });
    }
}
