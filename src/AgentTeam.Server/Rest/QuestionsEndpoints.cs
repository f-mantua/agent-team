using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Core.Domain;
using AgentTeam.Core.Services;
using AgentTeam.Server.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;

namespace AgentTeam.Server.Rest;

public static class QuestionsEndpoints
{
    public static void MapAuthenticated(RouteGroupBuilder project)
    {
        // 200 with the answer, 202 if the timeout expires first (the question stays sent).
        project.MapPost("/questions", async Task<Results<Ok<AskResponse>, Accepted<AskResponse>>> (
            AskRequest request, HttpContext http, TeamCore core, IHostApplicationLifetime lifetime, CancellationToken ct) =>
        {
            var res = await Shutdown.GuardAsync(lifetime, ct, token =>
                core.Sessions.DuringAsync(http.Caller().ProjectId, http.Bearer()!, false, token,
                    active => core.Questions.AskAsync(http.Caller(), request, active)));
            return res.Answer is null ? TypedResults.Accepted((string?)null, res) : TypedResults.Ok(res);
        });
        // The answer to a question: a session token (agent or human) or, from the web board, an answer or a write token.
        // The body is read here, not bound: the filter must refuse a wrong content type (board links) before it is parsed.
        project.MapPost("/questions/{questionId}/answer", async (string questionId, HttpContext http, TeamCore core, CancellationToken ct) =>
        {
            var request = await ReadAnswerAsync(http.Request, ct);
            return TypedResults.Created((string?)null, await core.Questions.AnswerAsync(http.Caller(), questionId, request.Body,
                ScopeOf(http.CallerTokenKind()), ct));
        }).AllowAnswerToken().WithMetadata(new WriteAllowed());
    }

    private static AnswerScope ScopeOf(TokenKind kind) => kind switch
    {
        TokenKind.Answer => AnswerScope.ToHuman,
        TokenKind.Write => AnswerScope.BetweenAgents,
        _ => AnswerScope.Any,
    };

    private static async Task<AnswerRequest> ReadAnswerAsync(HttpRequest request, CancellationToken ct)
    {
        try
        {
            if (request.HasJsonContentType() && await request.ReadFromJsonAsync<AnswerRequest>(TeamJson.Options, ct) is { Body: not null } body)
            {
                return body;
            }
        }
        catch (System.Text.Json.JsonException)
        {
        }
        throw TeamException.Validation("The body must be JSON like {\"body\": \"yes\"}.", ("field", "body"));
    }
}
