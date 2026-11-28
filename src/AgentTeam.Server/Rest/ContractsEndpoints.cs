using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Server.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AgentTeam.Server.Rest;

public static class ContractsEndpoints
{
    public static void MapAuthenticated(RouteGroupBuilder project)
    {
        project.MapPost("/contracts/{name}/versions", async (string projectId, string name, PublishContractRequest request,
            HttpContext http, TeamCore core, CancellationToken ct) =>
        {
            var v = await core.Contracts.PublishAsync(http.Caller(), name, request, ct);
            return TypedResults.Created(Routes.Fill(Routes.Contract, ("projectId", projectId), ("name", name)) + $"?version={v.Version}", v);
        });
        project.MapGet("/contracts", (HttpContext http, TeamCore core, CancellationToken ct) => core.Contracts.ListAsync(http.Caller(), ct));
        project.MapGet("/contracts/{name}", (string name, int? version, HttpContext http, TeamCore core, CancellationToken ct) =>
            core.Contracts.GetAsync(http.Caller(), name, version, ct));
        project.MapPost("/contracts/{name}/subscribe", async (string name, HttpContext http, TeamCore core, CancellationToken ct) =>
        {
            await core.Contracts.SubscribeAsync(http.Caller(), name, ct);
            return TypedResults.NoContent();
        });
        project.MapDelete("/contracts/{name}/subscribe", async (string name, HttpContext http, TeamCore core, CancellationToken ct) =>
        {
            await core.Contracts.UnsubscribeAsync(http.Caller(), name, ct);
            return TypedResults.NoContent();
        });
    }
}
