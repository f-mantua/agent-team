using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Core.Domain;
using AgentTeam.Server.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AgentTeam.Server.Rest;

/// <summary>010: permission requests (specs/010-permission-delegation/contracts/permissions-api.md).</summary>
public static class PermissionsEndpoints
{
    public static void MapAuthenticated(RouteGroupBuilder project)
    {
        project.MapPost("/permissions", async (CreatePermissionRequest request, HttpContext http, TeamCore core, CancellationToken ct) =>
            TypedResults.Created((string?)null, await core.Permissions.CreateAsync(http.Caller(), request, ct)));

        project.MapGet("/permissions", (bool? open, int? limit, HttpContext http, TeamCore core, CancellationToken ct) =>
            core.Permissions.ListAsync(http.Caller(), open ?? true, limit ?? 50, ct)).AllowBoardLink();

        project.MapGet("/permissions/{permissionId}", (string permissionId, HttpContext http, TeamCore core, CancellationToken ct) =>
            core.Permissions.GetAsync(http.Caller(), permissionId, ct));

        // The body is read here, not bound: the filter must refuse a wrong content type (answer links) before it is parsed.
        project.MapPost("/permissions/{permissionId}/answer", async (string permissionId, HttpContext http, TeamCore core, CancellationToken ct) =>
        {
            var answer = await ReadAnswerAsync(http.Request, ct);
            return await core.Permissions.AnswerAsync(http.Caller(), permissionId, answer.Verdict, answer.Reason, ct);
        }).AllowAnswerToken();

        project.MapPost("/permissions/{permissionId}/cancel", (string permissionId, HttpContext http, TeamCore core, CancellationToken ct) =>
            core.Permissions.CancelAsync(http.Caller(), permissionId, ct));
    }

    private static async Task<AnswerPermissionRequest> ReadAnswerAsync(HttpRequest request, CancellationToken ct)
    {
        try
        {
            if (request.HasJsonContentType() && await request.ReadFromJsonAsync<AnswerPermissionRequest>(TeamJson.Options, ct) is { } body)
            {
                return body;
            }
        }
        catch (System.Text.Json.JsonException)
        {
        }
        throw TeamException.Validation("The body must be JSON like {\"verdict\": \"approve\", \"reason\": \"...\"}; verdict: approve, deny, escalate or block.",
            ("field", "verdict"));
    }
}
