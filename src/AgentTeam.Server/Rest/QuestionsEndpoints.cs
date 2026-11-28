using AgentTeam.Contracts;
using AgentTeam.Core;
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
            var res = await Shutdown.GuardAsync(lifetime, ct, token => core.Questions.AskAsync(http.Caller(), request, token));
            return res.Answer is null ? TypedResults.Accepted((string?)null, res) : TypedResults.Ok(res);
        });
    }
}
