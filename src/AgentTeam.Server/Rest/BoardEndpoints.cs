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
        project.MapPost("/board/access", async (HttpContext http, TeamCore core, CancellationToken ct) =>
        {
            var serverUrl = $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}";
            return TypedResults.Created((string?)null, await core.Board.CreateAccessAsync(http.Caller(), serverUrl, ct));
        });
        project.MapDelete("/board/access", async (HttpContext http, TeamCore core, CancellationToken ct) =>
        {
            await core.Board.RevokeAccessAsync(http.Caller(), ct);
            return TypedResults.NoContent();
        });
        project.MapGet("/board/view", (HttpContext http, TeamCore core, CancellationToken ct) =>
            core.Board.GetViewAsync(http.Caller(), ct)).AllowBoardLink();
        // Same path as POST messages (send): GET is the human's feed.
        project.MapGet("/messages", (string? agent, string? thread, string? type, string? task, string? before, int? limit,
            HttpContext http, TeamCore core, CancellationToken ct) =>
            core.Board.QueryMessagesAsync(http.Caller(), new MessageQuery
            {
                Agent = agent,
                Thread = thread,
                Type = ParseType(type),
                Task = task,
                Before = before,
                Limit = limit ?? MessageQuery.DefaultLimit,
            }, ct)).AllowBoardLink();
    }

    private static MessageType? ParseType(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null
        : Enum.TryParse<MessageType>(value.Trim(), ignoreCase: true, out var t) && Enum.IsDefined(t) && !char.IsDigit(value.Trim()[0]) ? t
        : throw TeamException.Validation(
            $"Invalid type: '{value}'. Use {string.Join(", ", Enum.GetNames<MessageType>().Select(n => n.ToLowerInvariant()))}.",
            ("field", "type"));
}
