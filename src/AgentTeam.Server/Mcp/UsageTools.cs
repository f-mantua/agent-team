using AgentTeam.Contracts;
using AgentTeam.Core;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentTeam.Server.Mcp;

[McpServerToolType]
public sealed class UsageTools(TeamCore core, McpSessions sessions)
{
    [McpServerTool(Name = McpToolNames.GetUsage)]
    [System.ComponentModel.Description("Read your own runner usage, coverage and holds.")]
    public Task<CallToolResult> GetUsage(McpServer server, CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () => await core.Usage.GetAsync(
            await sessions.For(core, server).RequireAgentAsync(cancellationToken), cancellationToken));
}
