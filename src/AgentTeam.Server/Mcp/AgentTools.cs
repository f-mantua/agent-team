using System.ComponentModel;
using AgentTeam.Contracts;
using AgentTeam.Core;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentTeam.Server.Mcp;

/// <summary>Tool MCP di identità e membri del team (contracts/mcp-tools.md).</summary>
[McpServerToolType]
public sealed class AgentTools(TeamCore core, McpSessions sessions)
{
    [McpServerTool(Name = McpToolNames.Join, Idempotent = true)]
    [Description("Unisciti al team del progetto e lega questa sessione al tuo agente. Chiamalo per primo, " +
        "prima di ogni altro tool, e richiamalo se ricevi 'not_joined'. Con lo stesso nome, ruolo e team " +
        "riprendi la tua identità e ritrovi la tua inbox.")]
    public Task<CallToolResult> Join(
        McpServer server,
        [Description("Nome dell'agente, unico nel progetto (minuscolo, es. 'dev-1').")] string name,
        [Description("Ruolo: 'lead', 'dev', 'tester', 'reviewer' o un ruolo custom.")] string role,
        [Description("CLI da cui lavori: copilot, claude, codex, other.")] CliKind cliKind = CliKind.Other,
        [Description("Team di appartenenza (default 'default').")] string? team = null,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(() => sessions.For(core, server).JoinAsync(new JoinRequest { Name = name, Role = role, CliKind = cliKind, Team = team }, cancellationToken));

    [McpServerTool(Name = McpToolNames.WhoAmI, ReadOnly = true)]
    [Description("Chi sei: nome, indirizzo, team, ruolo e stato dell'agente legato a questa sessione.")]
    public Task<CallToolResult> WhoAmI(McpServer server, CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () => await core.Agents.GetMeAsync(await sessions.For(core, server).RequireAgentAsync(cancellationToken), cancellationToken));
}
