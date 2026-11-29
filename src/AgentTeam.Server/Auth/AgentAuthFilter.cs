using AgentTeam.Core;
using AgentTeam.Core.Domain;
using Microsoft.AspNetCore.Builder;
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

        var caller = await core.Agents.ResolveCallerAsync(projectId, token, http.RequestAborted);
        if (caller.Kind == TokenKind.Board && http.GetEndpoint()?.Metadata.GetMetadata<BoardLinkAllowed>() is null)
        {
            throw TeamException.Of(Contracts.ErrorCodes.Unauthorized,
                "A board link works only for the web board (reading the board and commenting): use the human's session token.");
        }
        http.Items[CallerKey] = caller.Agent;
        return await next(context);
    }
}

/// <summary>Endpoint metadata: a board link token may call this endpoint (what the web board page does).</summary>
public sealed class BoardLinkAllowed
{
    public static readonly BoardLinkAllowed Instance = new();

    private BoardLinkAllowed()
    {
    }
}

public static class BoardLinkExtensions
{
    /// <summary>Lets board link tokens call the endpoint (protocol §7).</summary>
    public static TBuilder AllowBoardLink<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(BoardLinkAllowed.Instance);
}

public static class HttpContextExtensions
{
    public static Agent Caller(this HttpContext http) =>
        http.Items[AgentAuthFilter.CallerKey] as Agent
        ?? throw new InvalidOperationException("Unauthenticated endpoint: AgentAuthFilter is missing.");
}
