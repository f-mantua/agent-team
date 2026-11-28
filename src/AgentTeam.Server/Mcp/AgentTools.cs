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

    [McpServerTool(Name = McpToolNames.ListMembers, ReadOnly = true)]
    [Description("Elenca i membri attivi del progetto con indirizzo, ruolo e stato (idle, busy, waiting, offline). " +
        "Usalo per scoprire a chi scrivere (es. il tester o il lead del tuo team).")]
    public Task<CallToolResult> ListMembers(
        McpServer server,
        [Description("Filtra per team (opzionale).")] string? team = null,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
        {
            var call = sessions.For(core, server);
            await call.RequireAgentAsync(cancellationToken);
            return await core.Agents.ListAsync(call.ProjectId, team, cancellationToken);
        });

    [McpServerTool(Name = McpToolNames.SetStatus, Idempotent = true)]
    [Description("Imposta il tuo stato: 'busy' mentre lavori a un passo, 'idle' quando hai finito e sei disponibile.")]
    public Task<CallToolResult> SetStatus(
        McpServer server,
        [Description("Nuovo stato: 'idle' o 'busy'.")] AgentStatus status,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
            await core.Agents.SetStatusAsync(await sessions.For(core, server).RequireAgentAsync(cancellationToken), status, cancellationToken));
}
