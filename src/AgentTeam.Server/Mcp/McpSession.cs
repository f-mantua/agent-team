using System.Runtime.CompilerServices;
using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Core.Domain;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ModelContextProtocol.Server;

namespace AgentTeam.Server.Mcp;

/// <summary>
/// Stato di una sessione MCP: il progetto (fissato dalla route all'initialize) e il token
/// dell'agente legato dal tool `join`.
/// </summary>
public sealed class McpSessionState(string projectId)
{
    private volatile string? _token;

    public string ProjectId { get; } = projectId;

    public string? Token => _token;

    public void Bind(string token) => _token = token;

    public void Unbind() => _token = null;
}

/// <summary>
/// Registro delle sessioni MCP. Le opzioni del server sono per sessione (create all'initialize
/// e passate a ConfigureSessionOptions), quindi le usiamo come chiave: lo stato vive quanto la
/// sessione, senza dipendere da SessionId o dall'URL delle richieste successive.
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
    /// Contesto della chiamata per la sessione di <paramref name="server"/>. Una sessione è valida solo
    /// sull'URL del proprio progetto: riusarne l'id su /mcp/{altro} → forbidden_project.
    /// </summary>
    public McpCall For(TeamCore core, McpServer server)
    {
        var state = Get(server);
        if (http.HttpContext?.GetRouteValue(McpSetup.ProjectRouteKey) is string route && route != state.ProjectId)
        {
            throw TeamException.Of(ErrorCodes.ForbiddenProject,
                "Questa sessione MCP appartiene a un altro progetto: apri una nuova sessione sull'URL /mcp/{projectId} del progetto giusto.");
        }
        return new McpCall(core, state);
    }

    public McpSessionState Get(McpServer server) =>
        _states.TryGetValue(server.ServerOptions, out var state)
            ? state
            : throw new InvalidOperationException("Sessione MCP senza progetto: ConfigureSessionOptions non eseguito.");
}

/// <summary>Contesto di una chiamata di tool: progetto della sessione e agente legato.</summary>
public sealed class McpCall(TeamCore core, McpSessionState state)
{
    public TeamCore Core { get; } = core;

    public string ProjectId => state.ProjectId;

    public async Task<JoinResponse> JoinAsync(JoinRequest request, CancellationToken ct)
    {
        var joined = await Core.Agents.JoinAsync(ProjectId, request, ct);
        state.Bind(joined.Token);
        return joined;
    }

    /// <summary>
    /// Agente legato alla sessione. Progetto inesistente → project_not_found (prima di tutto);
    /// sessione senza join o token non più valido → not_joined.
    /// </summary>
    public async Task<Agent> RequireAgentAsync(CancellationToken ct)
    {
        var token = state.Token;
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
            // Es. un nuovo join con lo stesso nome da un'altra sessione ha sostituito il token.
            state.Unbind();
            throw NotJoined();
        }
    }

    private static TeamException NotJoined() => TeamException.Of(ErrorCodes.NotJoined,
        "Questa sessione MCP non è legata a nessun agente: chiama prima il tool 'join' con name, role e cliKind.");
}
