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

    private const string Prefixed =
        "a.project_id, a.name, a.team, a.role, a.cli_kind, a.manual_status, a.token_hash, a.last_seen_at, a.joined_at, a.left_at";

    public async Task InsertAsync(Agent agent)
    {
        await db.ExecuteAsync($"""
            INSERT INTO agents ({Columns})
            VALUES ($p, $name, $team, $role, $cli, $status, $token, $seen, $joined, $left)
            """, Params(agent));
        await AddTokenAsync(agent.ProjectId, agent.Name, agent.TokenHash, agent.JoinedAt);
    }

    public async Task AddTokenAsync(string projectId, string agent, string tokenHash, DateTimeOffset at, TokenKind kind = TokenKind.Session,
        DateTimeOffset? expiresAt = null, string? sessionId = null)
    {
        var id = sessionId ?? Guid.NewGuid().ToString("N");
        var scope = kind != TokenKind.Session ? "board" : agent == Names.HumanAgent ? "human" : "agent";
        await db.ExecuteAsync("""
            INSERT OR IGNORE INTO access_sessions(id,project_id,agent,scope) VALUES($id,$p,$agent,$scope);
            INSERT INTO agent_tokens(project_id,agent,token_hash,created_at,kind,expires_at,session_id)
            VALUES($p,$agent,$hash,$at,$kind,$expires,$id)
            """, ("$id",id), ("$p",projectId), ("$agent",agent), ("$scope",scope), ("$hash",tokenHash),
            ("$at",Date(at)), ("$kind",Enum(kind)), ("$expires",Date(expiresAt ?? at.AddDays(kind == TokenKind.Session ? 30 : 1))));
    }

    public Task RemoveExpiredTokensAsync(DateTimeOffset now) =>
        db.ExecuteAsync("DELETE FROM agent_tokens WHERE expires_at IS NOT NULL AND expires_at <= $now", ("$now", Date(now)));

    public Task RevokeTokensAsync(string projectId, string agent, DateTimeOffset at, TokenKind? kind = null) =>
        db.ExecuteAsync("""
            UPDATE access_sessions SET revoked_at = $at
            WHERE project_id = $p AND agent = $agent AND revoked_at IS NULL
              AND EXISTS (SELECT 1 FROM agent_tokens t WHERE t.session_id = access_sessions.id AND ($kind IS NULL OR t.kind = $kind))
              AND NOT EXISTS (SELECT 1 FROM agent_tokens t WHERE t.session_id = access_sessions.id AND $kind IS NOT NULL AND t.kind <> $kind);
            DELETE FROM agent_tokens
            WHERE project_id = $p AND agent = $agent AND ($kind IS NULL OR kind = $kind);
            """, ("$p", projectId), ("$agent", agent), ("$at", Date(at)), ("$kind", EnumOrNull(kind)));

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

    public Task<TokenMatch?> FindByTokenHashAsync(string projectId, string tokenHash) =>
        db.FirstOrDefaultAsync($"""
            SELECT {Prefixed}, t.kind AS token_kind, t.created_at AS token_created_at, t.expires_at AS token_expires_at FROM agents a
            JOIN agent_tokens t ON t.project_id = a.project_id AND t.agent = a.name
            WHERE a.project_id = $p AND t.token_hash = $token LIMIT 1
            """, r => new TokenMatch(Map(r), r.Enum<TokenKind>("token_kind"), r.Date("token_created_at"),
                r.DateOrNull("token_expires_at")),
            ("$p", projectId), ("$token", tokenHash));

    public async Task<string?> FindProjectOfTokenAsync(string tokenHash) =>
        (string?)await db.ScalarAsync("SELECT project_id FROM agent_tokens WHERE token_hash = $token LIMIT 1", ("$token", tokenHash));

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
