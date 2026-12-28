using AgentTeam.Contracts;
using AgentTeam.Core;
using static AgentTeam.Storage.Sqlite.SqliteValues;

namespace AgentTeam.Storage.Sqlite.Repositories;

internal sealed class AdmissionRepository(SqliteDb db) : IAdmissionRepository
{
    public Task SetAdminAsync(string hash, DateTimeOffset expires) =>
        db.ExecuteAsync("INSERT OR REPLACE INTO instance_admin VALUES(1,$hash,$expires)",
            ("$hash",hash), ("$expires",Date(expires)));

    public async Task<bool> IsAdminAsync(string hash, DateTimeOffset now) =>
        await db.ScalarAsync("SELECT 1 FROM instance_admin WHERE token_hash=$hash AND expires_at>$now",
            ("$hash",hash), ("$now",Date(now))) != null;

    public Task AddInviteAsync(string project, string hash, InvitationRequest binding, DateTimeOffset expires) =>
        db.ExecuteAsync("""
            INSERT INTO invitations(project_id,invitation_hash,agent,team,role,expires_at)
            VALUES($p,$hash,$agent,$team,$role,$expires)
            """, ("$p",project), ("$hash",hash), ("$agent",binding.Name), ("$team",binding.Team),
            ("$role",binding.Role), ("$expires",Date(expires)));

    public Task InvalidateInvitesAsync(string project, DateTimeOffset now) =>
        db.ExecuteAsync("UPDATE invitations SET used_at=$now WHERE project_id=$p AND used_at IS NULL",
            ("$p", project), ("$now", Date(now)));

    public async Task<bool> ConsumeAsync(string project, string hash, InvitationRequest binding, DateTimeOffset now) =>
        await db.ExecuteAsync("""
            UPDATE invitations SET used_at=$now WHERE project_id=$p AND agent=$agent AND used_at IS NULL
            AND EXISTS (SELECT 1 FROM invitations AS candidate WHERE candidate.project_id=$p
                AND candidate.invitation_hash=$hash AND candidate.agent=$agent AND candidate.team=$team
                AND candidate.role=$role AND candidate.used_at IS NULL AND candidate.expires_at>$now)
            """, ("$p",project), ("$hash",hash), ("$agent",binding.Name), ("$team",binding.Team),
            ("$role",binding.Role), ("$now",Date(now))) > 0;

    public async Task<bool> HasSessionAsync(string project, string name, DateTimeOffset now) =>
        await db.ScalarAsync("""
            SELECT 1 FROM agent_tokens WHERE project_id=$p AND agent=$agent AND kind='session'
            AND (expires_at IS NULL OR expires_at>$now) LIMIT 1
            """, ("$p",project), ("$agent",name), ("$now",Date(now))) != null;
}
