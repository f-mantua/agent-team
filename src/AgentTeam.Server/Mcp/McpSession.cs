using System.Runtime.CompilerServices;
using AgentTeam.Contracts;
using AgentTeam.Server.Auth;
using AgentTeam.Core;
using AgentTeam.Core.Domain;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ModelContextProtocol.Server;

namespace AgentTeam.Server.Mcp;

/// <summary>
/// State of an MCP session: the project (fixed by the route at initialize) and the token
/// of the agent bound by the `join` tool.
/// </summary>
public sealed class McpSessionState(string projectId)
{
    private string? _token;

    public string ProjectId { get; } = projectId;

    public string? Token => Volatile.Read(ref _token);

    public void Bind(string token) => Volatile.Write(ref _token, token);

    public void Unbind(string expected) => Interlocked.CompareExchange(ref _token, null, expected);
}

/// <summary>
/// Registry of MCP sessions. Server options are per session (created at initialize
/// and passed to ConfigureSessionOptions), so we use them as the key: the state lives as long as the
/// session, without depending on SessionId or on the URL of later requests.
/// </summary>
public sealed class McpSessions(IHttpContextAccessor http)
{
    private readonly ConditionalWeakTable<McpServerOptions, McpSessionState> _states = [];

    public McpSessionState Register(McpServerOptions options, string projectId)
    {
        var state = new McpSessionState(projectId);
        _states.AddOrUpdate(options, state);
        return state;
    }

    /// <summary>
    /// Call context for the session of <paramref name="server"/>. A session is valid only
    /// on its own project's URL: reusing its id on /mcp/{other} → forbidden_project.
    /// </summary>
    public McpCall For(TeamCore core, McpServer server)
    {
        var state = Get(server);
        if (http.HttpContext?.GetRouteValue(McpSetup.ProjectRouteKey) is string route && route != state.ProjectId)
        {
            throw TeamException.Of(ErrorCodes.ForbiddenProject,
                "This MCP session belongs to another project: open a new session on the /mcp/{projectId} URL of the right project.");
        }
        return new McpCall(core, state, http.HttpContext?.Bearer());
    }

    public McpSessionState Get(McpServer server) =>
        _states.TryGetValue(server.ServerOptions, out var state)
            ? state
            : throw new InvalidOperationException("MCP session without a project: ConfigureSessionOptions did not run.");
}

/// <summary>Context of a tool call: the session's project and the bound agent.</summary>
public sealed class McpCall(TeamCore core, McpSessionState state, string? bearer = null)
{
    public TeamCore Core { get; } = core;

    // Authenticate and monitor the same grant, even if a concurrent call renews it.
    internal string? Token { get; } = state.Token;

    public async Task<RenewalDto> RenewAsync(CancellationToken ct)
    {
        var result = await Core.Sessions.RenewAsync(ProjectId, Token, ct);
        state.Bind(result.Token);
        return result;
    }

    public string ProjectId => state.ProjectId;

    public async Task<JoinResponse> JoinAsync(JoinRequest request, CancellationToken ct)
    {
        var joined = await Core.Agents.EnrollAsync(ProjectId, request, Token ?? bearer, ct);
        state.Bind(joined.Token);
        return joined;
    }

    /// <summary>
    /// Agent bound to the session. Nonexistent project → project_not_found (checked first);
    /// session without a join, or a token no longer valid → not_joined.
    /// </summary>
    public async Task<Agent> RequireAgentAsync(CancellationToken ct)
    {
        var token = Token;
        if (token is null)
        {
            await Core.Projects.GetAsync(ProjectId, ct);
            throw NotJoined();
        }
        try
        {
            return await Core.Agents.ResolveAsync(ProjectId, token, ct);
        }
        catch (TeamException ex) when (ex.Code == ErrorCodes.Unauthorized)
        {
            // E.g. a new join with the same name from another session replaced the token.
            state.Unbind(token);
            throw NotJoined();
        }
    }

    private static TeamException NotJoined() => TeamException.Of(ErrorCodes.NotJoined,
        "This MCP session is not bound to any agent: call the 'join' tool first with name, role and cliKind.");
}
