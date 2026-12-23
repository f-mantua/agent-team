using AgentTeam.Contracts;
using AgentTeam.Core;
using static AgentTeam.Storage.Sqlite.SqliteValues;

namespace AgentTeam.Storage.Sqlite.Repositories;

internal sealed class SessionRepository(SqliteDb db) : ISessionRepository
{
    // Revocation deletes the credentials (access is cut at the source) and keeps the session row: its access ended then.
    // A session that only expired has neither credentials nor revoked_at, and is not listed.
    public async Task<IReadOnlyList<SessionDto>> ListSessionsAsync(string project) =>
        await db.QueryAsync("""
            SELECT s.id,s.scope,s.agent,s.revoked_at,COALESCE(s.revoked_at,MAX(t.expires_at)) AS expires_at
            FROM access_sessions s LEFT JOIN agent_tokens t ON t.session_id=s.id AND t.project_id=s.project_id
            WHERE s.project_id=$p AND (s.revoked_at IS NOT NULL OR t.session_id IS NOT NULL) GROUP BY s.id ORDER BY s.id
            """, r => new SessionDto(r.Str("id"),r.Str("scope"),r.Str("agent"),r.Date("expires_at"),r.DateOrNull("revoked_at")),
            ("$p",project));

    public Task RevokeSessionAsync(string project, string id, DateTimeOffset now) =>
        db.ExecuteAsync("""
            UPDATE access_sessions SET revoked_at=$now WHERE project_id=$p AND id=$id AND revoked_at IS NULL;
            DELETE FROM agent_tokens WHERE project_id=$p AND session_id=$id;
            """, ("$p",project), ("$id",id), ("$now",Date(now)));

    public async Task<bool> RotateAsync(string? project, string oldHash, string newHash, DateTimeOffset now, DateTimeOffset expires) =>
        await db.ExecuteAsync(project == null
            ? "UPDATE instance_admin SET token_hash=$new,expires_at=$expires WHERE token_hash=$old AND expires_at>$now"
            : """
              UPDATE agent_tokens SET token_hash=$new,expires_at=$expires
              WHERE token_hash=$old AND project_id=$p AND kind='session' AND expires_at>$now
              """, ("$p",project), ("$new",newHash), ("$old",oldHash), ("$now",Date(now)), ("$expires",Date(expires))) == 1;
}
