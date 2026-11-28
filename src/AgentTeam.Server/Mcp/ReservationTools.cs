using System.ComponentModel;
using AgentTeam.Contracts;
using AgentTeam.Core;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentTeam.Server.Mcp;

/// <summary>Tool MCP delle prenotazioni di file (contracts/mcp-tools.md), su core.Reservations.</summary>
[McpServerToolType]
public sealed class ReservationTools(TeamCore core, McpSessions sessions)
{
    [McpServerTool(Name = McpToolNames.ReserveFiles)]
    [Description("Dichiara i file che stai per modificare, così gli altri agenti non ci lavorano in parallelo. " +
        "Se si sovrappongono a una prenotazione di un altro agente ricevi 'reservation_conflict' con chi li ha " +
        "prenotati (details.conflicts): coordinati con lui o con il lead. Rilasciali con release_files quando hai finito.")]
    public Task<CallToolResult> ReserveFiles(
        McpServer server,
        [Description("Percorsi o glob relativi alla root del progetto, es. [\"src/login/**\", \"README.md\"].")] string[] patterns,
        [Description("Perché li prenoti (es. il task su cui lavori).")] string? reason = null,
        [Description("Durata in minuti (default 120, massimo 1440).")] int? ttlMinutes = null,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
        {
            var caller = await sessions.For(core, server).RequireAgentAsync(cancellationToken);
            return await core.Reservations.ReserveAsync(caller,
                new ReserveFilesRequest { Patterns = patterns ?? [], Reason = reason, TtlMinutes = ttlMinutes }, cancellationToken);
        });

    [McpServerTool(Name = McpToolNames.ReleaseFiles, Idempotent = true)]
    [Description("Rilascia una tua prenotazione di file quando hai finito (dopo il push). Restituisce le " +
        "prenotazioni ancora attive nel progetto.")]
    public Task<CallToolResult> ReleaseFiles(
        McpServer server,
        [Description("Id della prenotazione restituito da reserve_files.")] string reservationId,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
        {
            var caller = await sessions.For(core, server).RequireAgentAsync(cancellationToken);
            await core.Reservations.ReleaseAsync(caller, reservationId, cancellationToken);
            return await core.Reservations.ListAsync(caller, cancellationToken);
        });

    [McpServerTool(Name = McpToolNames.ListReservations, ReadOnly = true)]
    [Description("Elenca le prenotazioni di file attive nel progetto: controllale prima di modificare file condivisi.")]
    public Task<CallToolResult> ListReservations(McpServer server, CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
            await core.Reservations.ListAsync(await sessions.For(core, server).RequireAgentAsync(cancellationToken), cancellationToken));
}
