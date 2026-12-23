using AgentTeam.Contracts;
using AgentTeam.Core;
using static AgentTeam.Storage.Sqlite.SqliteValues;

namespace AgentTeam.Storage.Sqlite.Repositories;

internal sealed class AdmissionRepository(SqliteDb db) : IAdmissionRepository
{
    public async Task<bool> CreateAdminAsync(string hash, DateTimeOffset expires) =>
        await db.ExecuteAsync("INSERT OR IGNORE INTO instance_admin VALUES(1,$hash,$expires)",
            ("$hash",hash), ("$expires",Date(expires))) == 1;

    public async Task<bool> IsAdminAsync(string hash, DateTimeOffset now) =>
        await db.ScalarAsync("SELECT 1 FROM instance_admin WHERE token_hash=$hash AND expires_at>$now",
            ("$hash",hash), ("$now",Date(now))) != null;

    public Task AddInviteAsync(string project, string hash, InvitationRequest binding, DateTimeOffset expires) =>
        db.ExecuteAsync("""
            INSERT INTO invitations(project_id,invitation_hash,agent,team,role,expires_at)
            VALUES($p,$hash,$agent,$team,$role,$expires)
            """, ("$p",project), ("$hash",hash), ("$agent",binding.Name), ("$team",binding.Team),
            ("$role",binding.Role), ("$expires",Date(expires)));

    public async Task<bool> ConsumeAsync(string project, string hash, InvitationRequest binding, DateTimeOffset now) =>
        await db.ExecuteAsync("""
            UPDATE invitations SET used_at=$now WHERE project_id=$p AND invitation_hash=$hash
            AND agent=$agent AND team=$team AND role=$role AND used_at IS NULL AND expires_at>$now
            """, ("$p",project), ("$hash",hash), ("$agent",binding.Name), ("$team",binding.Team),
            ("$role",binding.Role), ("$now",Date(now))) == 1;

    public async Task<bool> HasSessionAsync(string project, string name, DateTimeOffset now) =>
        await db.ScalarAsync("""
            SELECT 1 FROM agent_tokens WHERE project_id=$p AND agent=$agent AND kind='session'
            AND (expires_at IS NULL OR expires_at>$now) LIMIT 1
            """, ("$p",project), ("$agent",name), ("$now",Date(now))) != null;
}
