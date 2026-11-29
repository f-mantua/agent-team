using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;
using Microsoft.Data.Sqlite;
using static AgentTeam.Storage.Sqlite.SqliteValues;

namespace AgentTeam.Storage.Sqlite.Repositories;

/// <summary>Append-only events; the id (ULID) gives the order.</summary>
internal sealed class SqliteEventRepository(SqliteDb db) : IEventRepository
{
    public Task InsertAsync(TeamEvent teamEvent) =>
        db.ExecuteAsync("""
            INSERT INTO events (project_id, id, at, actor, kind, subject_id, data)
            VALUES ($p, $id, $at, $actor, $kind, $subject, $data)
            """,
            ("$p", teamEvent.ProjectId), ("$id", teamEvent.Id), ("$at", Date(teamEvent.At)), ("$actor", teamEvent.Actor),
            ("$kind", teamEvent.Kind), ("$subject", teamEvent.SubjectId), ("$data", teamEvent.DataJson));

    public async Task<IReadOnlyList<TeamEvent>> ListAsync(string projectId, string? afterId, int limit) =>
        await db.QueryAsync("""
            SELECT project_id, id, at, actor, kind, subject_id, data FROM events
            WHERE project_id = $p AND ($after IS NULL OR id > $after)
            ORDER BY id
            LIMIT $limit
            """, Map, ("$p", projectId), ("$after", afterId), ("$limit", Math.Max(limit, 0)));

    public async Task<string?> LastIdAsync(string projectId) =>
        await db.ScalarAsync("SELECT MAX(id) FROM events WHERE project_id = $p", ("$p", projectId)) as string;

    private static TeamEvent Map(SqliteDataReader r) => new(
        r.Str("id"), r.Str("project_id"), r.Date("at"), r.Str("actor"), r.Str("kind"), r.StrOrNull("subject_id"),
        r.StrOrNull("data"));
}
