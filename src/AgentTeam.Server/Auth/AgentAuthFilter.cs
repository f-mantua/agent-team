using AgentTeam.Core;
using AgentTeam.Core.Domain;
using Microsoft.AspNetCore.Http;

namespace AgentTeam.Server.Auth;

/// <summary>
/// Authenticates requests on /projects/{projectId}/...: Bearer token → project agent.
/// The calling agent is then available through <see cref="HttpContextExtensions.Caller"/>.
/// </summary>
public sealed class AgentAuthFilter(TeamCore core) : IEndpointFilter
{
    internal const string CallerKey = "agent-team.caller";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var projectId = http.Request.RouteValues["projectId"] as string ?? "";
        var header = http.Request.Headers.Authorization.ToString();
        var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : null;

        var agent = await core.Agents.ResolveAsync(projectId, token, http.RequestAborted);
        http.Items[CallerKey] = agent;
        return await next(context);
    }
}

public static class HttpContextExtensions
{
    public static Agent Caller(this HttpContext http) =>
        http.Items[AgentAuthFilter.CallerKey] as Agent
        ?? throw new InvalidOperationException("Unauthenticated endpoint: AgentAuthFilter is missing.");
}
