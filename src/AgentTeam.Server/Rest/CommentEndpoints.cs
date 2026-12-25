using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Server.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AgentTeam.Server.Rest;

/// <summary>Task comments for any project member (specs/002-web-board/contracts/rest-api.md).</summary>
public static class CommentEndpoints
{
    public static void MapAuthenticated(RouteGroupBuilder project)
    {
        project.MapPost("/tasks/{taskId}/comments", async (string projectId, string taskId, AddCommentRequest request, HttpContext http,
            TeamCore core, CancellationToken ct) =>
        {
            var comment = await core.Comments.AddAsync(http.Caller(), taskId, request, ct);
            return TypedResults.Created(Routes.Fill(Routes.TaskComments, ("projectId", projectId), ("taskId", comment.TaskNumber)), comment);
        }).WithMetadata(new WriteAllowed());
        project.MapGet("/tasks/{taskId}/comments", (string taskId, HttpContext http, TeamCore core, CancellationToken ct) =>
            core.Comments.ListAsync(http.Caller(), taskId, ct)).AllowBoardLink();
    }
}
