using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Server.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;

namespace AgentTeam.Server.Rest;

public static class QuestionsEndpoints
{
    public static void MapAuthenticated(RouteGroupBuilder project)
    {
        // 200 con la risposta, 202 se il timeout scade prima (la domanda resta inviata).
        project.MapPost("/questions", async Task<Results<Ok<AskResponse>, Accepted<AskResponse>>> (
            AskRequest request, HttpContext http, TeamCore core, CancellationToken ct) =>
        {
            var res = await core.Questions.AskAsync(http.Caller(), request, ct);
            return res.Answer is null ? TypedResults.Accepted((string?)null, res) : TypedResults.Ok(res);
        });
    }
}
