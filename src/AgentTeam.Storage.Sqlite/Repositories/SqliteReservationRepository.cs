using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;
using Microsoft.Data.Sqlite;
using static AgentTeam.Storage.Sqlite.SqliteValues;

namespace AgentTeam.Storage.Sqlite.Repositories;

/// <summary>Prenotazioni di file; attive se non rilasciate e non scadute.</summary>
internal sealed class SqliteReservationRepository(SqliteDb db) : IReservationRepository
{
    private const string Columns = "project_id, id, agent, patterns, reason, expires_at, released_at, created_at";

    public Task InsertAsync(FileReservation reservation) =>
        db.ExecuteAsync($"""
            INSERT INTO file_reservations ({Columns})
            VALUES ($p, $id, $agent, $patterns, $reason, $expires, $released, $created)
            """, Params(reservation));

    public Task UpdateAsync(FileReservation reservation) =>
        db.ExecuteAsync("""
            UPDATE file_reservations SET agent = $agent, patterns = $patterns, reason = $reason, expires_at = $expires,
                released_at = $released, created_at = $created
            WHERE project_id = $p AND id = $id
            """, Params(reservation));

    public Task<FileReservation?> GetAsync(string projectId, string id) =>
        db.FirstOrDefaultAsync($"SELECT {Columns} FROM file_reservations WHERE project_id = $p AND id = $id", Map,
            ("$p", projectId), ("$id", id));

    // Le date a larghezza fissa in UTC si confrontano correttamente come testo.
    public async Task<IReadOnlyList<FileReservation>> ListActiveAsync(string projectId, DateTimeOffset now) =>
        await db.QueryAsync($"""
            SELECT {Columns} FROM file_reservations
            WHERE project_id = $p AND released_at IS NULL AND expires_at > $now
            ORDER BY id
            """, Map, ("$p", projectId), ("$now", Date(now)));

    private static (string, object?)[] Params(FileReservation r) =>
    [
        ("$p", r.ProjectId), ("$id", r.Id), ("$agent", r.Agent), ("$patterns", Json(r.Patterns)), ("$reason", r.Reason),
        ("$expires", Date(r.ExpiresAt)), ("$released", DateOrNull(r.ReleasedAt)), ("$created", Date(r.CreatedAt)),
    ];

    private static FileReservation Map(SqliteDataReader r) => new(
        r.Str("id"), r.Str("project_id"), r.Str("agent"), r.Json<List<string>>("patterns"), r.StrOrNull("reason"),
        r.Date("expires_at"), r.DateOrNull("released_at"), r.Date("created_at"));
}
