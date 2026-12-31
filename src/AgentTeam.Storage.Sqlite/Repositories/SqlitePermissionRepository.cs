using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;
using Microsoft.Data.Sqlite;
using static AgentTeam.Storage.Sqlite.SqliteValues;

namespace AgentTeam.Storage.Sqlite.Repositories;

/// <summary>010: permission requests. The columns are what is searched; the record itself is one JSON value.</summary>
internal sealed class SqlitePermissionRepository(SqliteDb db) : IPermissionRepository
{
    public Task InsertAsync(Permission permission) =>
        db.ExecuteAsync("INSERT INTO permissions VALUES ($p, $id, $agent, $team, $open, $json)", Params(permission));

    public Task UpdateAsync(Permission permission) =>
        db.ExecuteAsync("""
            UPDATE permissions SET agent = $agent, team = $team, is_open = $open, permission_json = $json
            WHERE project_id = $p AND id = $id
            """, Params(permission));

    public Task<Permission?> GetAsync(string projectId, string id) =>
        db.FirstOrDefaultAsync("SELECT permission_json FROM permissions WHERE project_id = $p AND id = $id", Map, ("$p", projectId), ("$id", id));

    internal const string ByLeadQuestion = """
        SELECT permission_json FROM permissions
        WHERE project_id = $p AND json_extract(permission_json, '$.leadQuestionId') = $question
        """;

    public Task<Permission?> FindByLeadQuestionAsync(string projectId, string questionId) =>
        db.FirstOrDefaultAsync(ByLeadQuestion, Map, ("$p", projectId), ("$question", questionId));

    public async Task<IReadOnlyList<Permission>> ListAsync(string projectId, bool openOnly, string? team, string? agent, int limit) =>
        await db.QueryAsync("""
            SELECT permission_json FROM permissions
            WHERE project_id = $p AND (is_open = 1 OR $openOnly = 0) AND ($team IS NULL OR team = $team) AND ($agent IS NULL OR agent = $agent)
            ORDER BY id DESC LIMIT $limit
            """, Map, ("$p", projectId), ("$openOnly", openOnly ? 1 : 0), ("$team", team), ("$agent", agent), ("$limit", limit));

    public async Task<IReadOnlyList<Permission>> ListOpenAsync() =>
        await db.QueryAsync("SELECT permission_json FROM permissions WHERE is_open = 1 ORDER BY id", Map);

    private static (string, object?)[] Params(Permission p) =>
    [
        ("$p", p.ProjectId), ("$id", p.Id), ("$agent", p.Agent), ("$team", p.Team), ("$open", p.IsOpen() ? 1 : 0), ("$json", Json(p)),
    ];

    private static Permission Map(SqliteDataReader r) => r.Json<Permission>("permission_json");
}
