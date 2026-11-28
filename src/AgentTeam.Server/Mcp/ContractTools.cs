using System.ComponentModel;
using AgentTeam.Contracts;
using AgentTeam.Core;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentTeam.Server.Mcp;

/// <summary>MCP tools for versioned interface contracts (contracts/mcp-tools.md), on core.Contracts.</summary>
[McpServerToolType]
public sealed class ContractTools(TeamCore core, McpSessions sessions)
{
    private const string NameDescription = "Contract name (2-63 lowercase letters, digits or '-', e.g. 'login-api').";

    [McpServerTool(Name = McpToolNames.PublishContract)]
    [Description("Publish a new version of a shared interface (API, schema, file format) before " +
        "others build on it. The first publish creates the contract; each later publish bumps " +
        "the version and notifies subscribers. 256 KB max.")]
    public Task<CallToolResult> PublishContract(
        McpServer server,
        [Description(NameDescription)] string name,
        [Description("Full content of the new version (e.g. OpenAPI, signatures, JSON schema).")] string content,
        [Description("Summary of the changes from the previous version.")] string? summary = null,
        [Description("Contract description (used on creation).")] string? description = null,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
        {
            var caller = await sessions.For(core, server).RequireAgentAsync(cancellationToken);
            return await core.Contracts.PublishAsync(caller, name,
                new PublishContractRequest { Content = content, Summary = summary, Description = description }, cancellationToken);
        });

    [McpServerTool(Name = McpToolNames.GetContract, ReadOnly = true)]
    [Description("Read a contract: the latest version or a specific one. Read it before implementing " +
        "or using another agent's interface.")]
    public Task<CallToolResult> GetContract(
        McpServer server,
        [Description(NameDescription)] string name,
        [Description("Version to read (default: the latest).")] int? version = null,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
            await core.Contracts.GetAsync(await sessions.For(core, server).RequireAgentAsync(cancellationToken), name, version, cancellationToken));

    [McpServerTool(Name = McpToolNames.ListContracts, ReadOnly = true)]
    [Description("List the project's contracts with owner, latest version and subscribers.")]
    public Task<CallToolResult> ListContracts(McpServer server, CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
            await core.Contracts.ListAsync(await sessions.For(core, server).RequireAgentAsync(cancellationToken), cancellationToken));

    [McpServerTool(Name = McpToolNames.SubscribeContract, Idempotent = true)]
    [Description("Subscribe to a contract you use: on every new version you receive a message of type 'contract'. " +
        "Returns the contract with the list of subscribers.")]
    public Task<CallToolResult> SubscribeContract(
        McpServer server,
        [Description(NameDescription)] string name,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
        {
            var caller = await sessions.For(core, server).RequireAgentAsync(cancellationToken);
            await core.Contracts.SubscribeAsync(caller, name, cancellationToken);
            var all = await core.Contracts.ListAsync(caller, cancellationToken);
            return all.Single(c => string.Equals(c.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
        });
}
