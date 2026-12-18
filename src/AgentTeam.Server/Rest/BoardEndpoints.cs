using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Core.Domain;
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
        // The body is optional ({ "answer": true, "answerHours": 8 }): without it, only a board token (protocol 1.1).
        project.MapPost("/board/access", async (HttpContext http, TeamCore core, CancellationToken ct) =>
        {
            var serverUrl = $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}";
            var request = http.Request.ContentLength is > 0 || http.Request.Headers.TransferEncoding.Count > 0
                ? await http.Request.ReadFromJsonAsync<BoardAccessRequest>(TeamJson.Options, ct)
                : null;
            return TypedResults.Created((string?)null, await core.WebBoard.CreateAccessAsync(http.Caller(), serverUrl, request, ct));
        });
        project.MapDelete("/board/access", async (HttpContext http, TeamCore core, CancellationToken ct) =>
        {
            await core.WebBoard.RevokeAccessAsync(http.Caller(), ct);
            return TypedResults.NoContent();
        });
        project.MapGet("/board/view", (HttpContext http, TeamCore core, CancellationToken ct) =>
            core.WebBoard.GetViewAsync(http.Caller(), ct)).AllowBoardLink();
        // 007: what the Questions view lists; the human's session token or the board link.
        project.MapGet("/questions/open", (HttpContext http, TeamCore core, CancellationToken ct) =>
            core.WebBoard.OpenQuestionsAsync(http.Caller(), ct)).AllowBoardLink();
        // Same path as POST messages (send): GET is the human's feed.
        project.MapGet("/messages", (string? agent, string? thread, string? type, string? task, string? before, int? limit,
            HttpContext http, TeamCore core, CancellationToken ct) =>
            core.WebBoard.QueryMessagesAsync(http.Caller(), new MessageQuery
            {
                Agent = agent,
                Thread = thread,
                Type = ParseType(type),
                Task = task,
                Before = before,
                Limit = limit ?? MessageQuery.DefaultLimit,
            }, ct)).AllowBoardLink();
    }

    private static MessageType? ParseType(string? value) => EnumText.ParseOrNull<MessageType>(value, "type");
}
