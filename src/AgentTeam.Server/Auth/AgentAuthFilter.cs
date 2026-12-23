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
    internal const string KindKey = "agent-team.token-kind";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var projectId = http.Request.RouteValues["projectId"] as string ?? "";
        var token = http.Bearer();

        var caller = await core.Agents.ResolveCallerAsync(projectId, token, http.RequestAborted);
        if (caller.Kind == TokenKind.Board && http.GetEndpoint()?.Metadata.GetMetadata<BoardLinkAllowed>() is null)
        {
            throw TeamException.Of(Contracts.ErrorCodes.Unauthorized,
                "A board link works only for the web board (reading the board): use the human's session token.");
        }
        if (caller.Kind == TokenKind.Answer && http.GetEndpoint()?.Metadata.GetMetadata<AnswerTokenAllowed>() is null)
        {
            throw TeamException.Of(Contracts.ErrorCodes.Unauthorized,
                "An answer link only answers questions asked to the human: use the human's session token.");
        }
        if (caller.Kind == TokenKind.Write && http.GetEndpoint()?.Metadata.GetMetadata<WriteAllowed>() is null)
            throw TeamException.Of(Contracts.ErrorCodes.Unauthorized, "Board write grant does not allow this action.");
        if (caller.Kind is TokenKind.Answer or TokenKind.Write)
        {
            RequireBrowserRequest(http);
        }
        http.Items[CallerKey] = caller.Agent;
        http.Items[KindKey] = caller.Kind;
        return await next(context);
    }

    /// <summary>
    /// An answer token is for one page action: the request must be same-origin JSON (a form post or a cross-site
    /// request cannot carry it), whatever the browser does with the fragment.
    /// </summary>
    private static void RequireBrowserRequest(HttpContext http)
    {
        var request = http.Request;
        var origin = request.Headers.Origin.ToString();
        if (!string.Equals(origin, $"{request.Scheme}://{request.Host.Value}", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(request.ContentType?.Split(';')[0].Trim(), "application/json", StringComparison.OrdinalIgnoreCase))
        {
            throw TeamException.Of(Contracts.ErrorCodes.ForbiddenOrigin,
                "A browser grant works only from the board page of this server (same origin, JSON).");
        }
    }
}

/// <summary>Endpoint metadata: an answer token may call this endpoint (answering a question, 007).</summary>
public sealed class AnswerTokenAllowed
{
    public static readonly AnswerTokenAllowed Instance = new();

    private AnswerTokenAllowed()
    {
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

public sealed class WriteAllowed;

public static class BoardLinkExtensions
{
    /// <summary>Lets answer tokens call the endpoint (007).</summary>
    public static TBuilder AllowAnswerToken<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(AnswerTokenAllowed.Instance);

    /// <summary>Lets board link tokens call the endpoint (protocol §7).</summary>
    public static TBuilder AllowBoardLink<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(BoardLinkAllowed.Instance);
}

public static class HttpContextExtensions
{
    public static string? Bearer(this HttpContext http)
    {
        var header = http.Request.Headers.Authorization.ToString();
        return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : null;
    }

    /// <summary>The kind of token the request used (session, board link or answer link).</summary>
    public static TokenKind CallerTokenKind(this HttpContext http) =>
        http.Items[AgentAuthFilter.KindKey] is TokenKind kind ? kind : TokenKind.Session;

    public static Agent Caller(this HttpContext http) =>
        http.Items[AgentAuthFilter.CallerKey] as Agent
        ?? throw new InvalidOperationException("Unauthenticated endpoint: AgentAuthFilter is missing.");
}
