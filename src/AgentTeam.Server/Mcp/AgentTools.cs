using System.ComponentModel;
using AgentTeam.Contracts;
using AgentTeam.Core;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentTeam.Server.Mcp;

/// <summary>MCP tools for identity and team members (contracts/mcp-tools.md).</summary>
[McpServerToolType]
public sealed class AgentTools(TeamCore core, McpSessions sessions)
{
    [McpServerTool(Name = McpToolNames.Join, Idempotent = true)]
    [Description("Join the project's team and bind this session to your agent. Call it first, " +
        "before any other tool, and call it again if you get 'not_joined'. With the same name, role and team " +
        "you resume your identity and get your inbox back.")]
    public Task<CallToolResult> Join(
        McpServer server,
        [Description("Agent name, unique in the project (lowercase, e.g. 'dev-1').")] string name,
        [Description("Role: 'lead', 'dev', 'tester', 'reviewer' or a custom role.")] string role,
        [Description("The CLI you work from: copilot, claude, codex, other.")] CliKind cliKind = CliKind.Other,
        [Description("Team you belong to (default 'default').")] string? team = null,
        [Description("Single-use invitation for first enrollment. Resume with your current bearer.")] string? invitation = null,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(() => sessions.For(core, server).JoinAsync(new JoinRequest { Name = name, Role = role, CliKind = cliKind, Team = team, Invitation = invitation }, cancellationToken));

    [McpServerTool(Name = McpToolNames.RenewSession)]
    [Description("Rotate your current agent session before expiry and invalidate the previous token.")]
    public Task<CallToolResult> Renew(McpServer server, CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(() => sessions.For(core, server).RenewAsync(cancellationToken));

    [McpServerTool(Name = McpToolNames.WhoAmI, ReadOnly = true)]
    [Description("Who you are: name, address, team, role and status of the agent bound to this session.")]
    public Task<CallToolResult> WhoAmI(McpServer server, CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () => await core.Agents.GetMeAsync(await sessions.For(core, server).RequireAgentAsync(cancellationToken), cancellationToken));

    [McpServerTool(Name = McpToolNames.ListMembers, ReadOnly = true)]
    [Description("List the project's active members with address, role and status (idle, busy, waiting, offline). " +
        "Use it to find out whom to write to (e.g. the tester or your team's lead).")]
    public Task<CallToolResult> ListMembers(
        McpServer server,
        [Description("Filter by team (optional).")] string? team = null,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
        {
            var call = sessions.For(core, server);
            await call.RequireAgentAsync(cancellationToken);
            return await core.Agents.ListAsync(call.ProjectId, team, cancellationToken);
        });

    [McpServerTool(Name = McpToolNames.SetStatus, Idempotent = true)]
    [Description("Set your status: 'busy' while working on a step, 'idle' when you are done and available.")]
    public Task<CallToolResult> SetStatus(
        McpServer server,
        [Description("New status: 'idle' or 'busy'.")] AgentStatus status,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
            await core.Agents.SetStatusAsync(await sessions.For(core, server).RequireAgentAsync(cancellationToken), status, cancellationToken));
}
