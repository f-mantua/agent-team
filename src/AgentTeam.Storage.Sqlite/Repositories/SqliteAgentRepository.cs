using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;
using Microsoft.Data.Sqlite;
using static AgentTeam.Storage.Sqlite.SqliteValues;

namespace AgentTeam.Storage.Sqlite.Repositories;

internal sealed class SqliteAgentRepository(SqliteDb db) : IAgentRepository
{
    private const string Columns =
        "project_id, name, team, role, cli_kind, manual_status, token_hash, last_seen_at, joined_at, left_at";

    public Task InsertAsync(Agent agent) =>
        db.ExecuteAsync($"""
            INSERT INTO agents ({Columns})
            VALUES ($p, $name, $team, $role, $cli, $status, $token, $seen, $joined, $left)
            """, Params(agent));

    public Task UpdateAsync(Agent agent) =>
        db.ExecuteAsync("""
            UPDATE agents SET team = $team, role = $role, cli_kind = $cli, manual_status = $status,
                token_hash = $token, last_seen_at = $seen, joined_at = $joined, left_at = $left
            WHERE project_id = $p AND name = $name
            """, Params(agent));

    public Task<Agent?> GetAsync(string projectId, string name) =>
        db.FirstOrDefaultAsync($"SELECT {Columns} FROM agents WHERE project_id = $p AND name = $name", Map,
            ("$p", projectId), ("$name", name));

    public async Task<IReadOnlyList<Agent>> ListAsync(string projectId, string? team = null) =>
        await db.QueryAsync($"""
            SELECT {Columns} FROM agents
            WHERE project_id = $p AND ($team IS NULL OR team = $team)
            ORDER BY name
            """, Map, ("$p", projectId), ("$team", team));

    public Task<Agent?> FindByTokenHashAsync(string projectId, string tokenHash) =>
        db.FirstOrDefaultAsync($"SELECT {Columns} FROM agents WHERE project_id = $p AND token_hash = $token LIMIT 1", Map,
            ("$p", projectId), ("$token", tokenHash));

    public async Task<string?> FindProjectOfTokenAsync(string tokenHash) =>
        (string?)await db.ScalarAsync("SELECT project_id FROM agents WHERE token_hash = $token LIMIT 1", ("$token", tokenHash));

    private static (string, object?)[] Params(Agent a) =>
    [
        ("$p", a.ProjectId), ("$name", a.Name), ("$team", a.Team), ("$role", a.Role), ("$cli", Enum(a.CliKind)),
        ("$status", Enum(a.ManualStatus)), ("$token", a.TokenHash), ("$seen", Date(a.LastSeenAt)),
        ("$joined", Date(a.JoinedAt)), ("$left", DateOrNull(a.LeftAt)),
    ];

    private static Agent Map(SqliteDataReader r) => new(
        r.Str("project_id"), r.Str("name"), r.Str("team"), r.Str("role"), r.Enum<CliKind>("cli_kind"),
        r.Str("token_hash"), r.Enum<AgentStatus>("manual_status"), r.Date("last_seen_at"), r.Date("joined_at"),
        r.DateOrNull("left_at"));
}
