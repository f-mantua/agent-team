using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Core.Domain;
using AgentTeam.Server.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AgentTeam.Server.Rest;

public static class TasksEndpoints
{
    public static void MapAuthenticated(RouteGroupBuilder project)
    {
        project.MapPost("/tasks", async (string projectId, CreateTaskRequest request, HttpContext http, TeamCore core, CancellationToken ct) =>
        {
            var task = await core.Tasks.CreateAsync(http.Caller(), request, ct);
            return TypedResults.Created(Routes.Fill(Routes.Task, ("projectId", projectId), ("taskId", task.Number)), task);
        }).WithMetadata(new WriteAllowed());
        project.MapGet("/tasks", (string? status, string? assignee, string? team, bool? mine, HttpContext http, TeamCore core, CancellationToken ct) =>
            core.Tasks.ListAsync(http.Caller(), ParseStatus(status), assignee, team, mine ?? false, ct));
        project.MapPost("/tasks/release", (ReleaseTasksRequest request, HttpContext http, TeamCore core, CancellationToken ct) =>
            core.Releases.ReleaseAsync(http.Caller(), request, ct));
        project.MapGet("/tasks/{taskId}", (string taskId, HttpContext http, TeamCore core, CancellationToken ct) =>
            core.Tasks.GetAsync(http.Caller(), taskId, ct)).AllowBoardLink();
        project.MapPost("/tasks/{taskId}/claim", (string taskId, ClaimTaskRequest? request, HttpContext http, TeamCore core, CancellationToken ct) =>
            core.Tasks.ClaimAsync(http.Caller(), taskId, request?.ExpectedVersion, ct));
        project.MapPost("/tasks/{taskId}/assign", (string taskId, AssignTaskRequest request, HttpContext http, TeamCore core, CancellationToken ct) =>
        {
            RequireVersion(http, request.ExpectedVersion);
            return core.Tasks.AssignAsync(http.Caller(), taskId, request.Assignee, ct, request.ExpectedVersion);
        }).WithMetadata(new WriteAllowed());
        project.MapPost("/tasks/{taskId}/status", (string taskId, UpdateTaskStatusRequest request, HttpContext http, TeamCore core, CancellationToken ct) =>
        {
            RequireVersion(http, request.ExpectedVersion);
            return core.Tasks.UpdateStatusAsync(http.Caller(), taskId, request, ct);
        }).WithMetadata(new WriteAllowed());
    }

    private static void RequireVersion(HttpContext http, int? version)
    {
        if (http.CallerTokenKind() == TokenKind.Write && version is null)
            throw TeamException.Validation("Board changes require expectedVersion.");
    }

    private static TaskState? ParseStatus(string? value) => EnumText.ParseOrNull<TaskState>(value, "status");
}
