using System.ComponentModel;
using AgentTeam.Contracts;
using AgentTeam.Core;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentTeam.Server.Mcp;

/// <summary>MCP file reservation tools (contracts/mcp-tools.md), on core.Reservations.</summary>
[McpServerToolType]
public sealed class ReservationTools(TeamCore core, McpSessions sessions)
{
    [McpServerTool(Name = McpToolNames.ReserveFiles)]
    [Description("Declare the files you are about to modify, so other agents do not work on them in parallel. " +
        "If they overlap another agent's reservation you get 'reservation_conflict' with who has " +
        "reserved them (details.conflicts): coordinate with them or with the lead. Release them with release_files when you are done.")]
    public Task<CallToolResult> ReserveFiles(
        McpServer server,
        [Description("Paths or globs relative to the project root, e.g. [\"src/login/**\", \"README.md\"].")] string[] patterns,
        [Description("Why you are reserving them (e.g. the task you are working on).")] string? reason = null,
        [Description("Duration in minutes (default 120, max 1440).")] int? ttlMinutes = null,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
        {
            var caller = await sessions.For(core, server).RequireAgentAsync(cancellationToken);
            return await core.Reservations.ReserveAsync(caller,
                new ReserveFilesRequest { Patterns = patterns ?? [], Reason = reason, TtlMinutes = ttlMinutes }, cancellationToken);
        });

    [McpServerTool(Name = McpToolNames.ReleaseFiles, Idempotent = true)]
    [Description("Release one of your file reservations when you are done (after pushing). Returns the " +
        "reservations still active in the project.")]
    public Task<CallToolResult> ReleaseFiles(
        McpServer server,
        [Description("Reservation id returned by reserve_files.")] string reservationId,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
        {
            var caller = await sessions.For(core, server).RequireAgentAsync(cancellationToken);
            await core.Reservations.ReleaseAsync(caller, reservationId, cancellationToken);
            return await core.Reservations.ListAsync(caller, cancellationToken);
        });

    [McpServerTool(Name = McpToolNames.ListReservations, ReadOnly = true)]
    [Description("List the active file reservations in the project: check them before modifying shared files.")]
    public Task<CallToolResult> ListReservations(McpServer server, CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
            await core.Reservations.ListAsync(await sessions.For(core, server).RequireAgentAsync(cancellationToken), cancellationToken));
}
