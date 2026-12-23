using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using Microsoft.Data.Sqlite;
using static AgentTeam.Storage.Sqlite.SqliteValues;

namespace AgentTeam.Storage.Sqlite.Repositories;

internal sealed class SqliteUsageRepository(SqliteDb db) : IUsageRepository
{
    public async Task<UsagePolicy> PolicyAsync(string project, string agent) =>
        await db.FirstOrDefaultAsync("SELECT policy_json FROM usage_policies WHERE project_id=$p AND agent=$a",
            r => r.Json<UsagePolicy>("policy_json"), ("$p", project), ("$a", agent)) ?? new();

    public Task SavePolicyAsync(string project, string agent, UsagePolicy policy) =>
        db.ExecuteAsync("INSERT OR REPLACE INTO usage_policies VALUES ($p,$a,$policy)",
            ("$p", project), ("$a", agent), ("$policy", Json(policy)));

    public Task<List<(string Scope, UsageHold Hold)>> HoldsAsync(string project) =>
        db.QueryAsync("SELECT * FROM usage_holds WHERE project_id=$p",
            r => (r.Str("scope"), new UsageHold(r.Str("reason"), r.DateOrNull("retry_at"))), ("$p", project));

    public Task HoldAsync(string project, string scope, UsageHold hold) =>
        db.ExecuteAsync("INSERT OR REPLACE INTO usage_holds VALUES ($p,$s,$r,$at)",
            ("$p", project), ("$s", scope), ("$r", hold.Reason), ("$at", DateOrNull(hold.RetryAt)));

    public Task ClearAsync(string project, string scope, string reason) =>
        db.ExecuteAsync("DELETE FROM usage_holds WHERE project_id=$p AND scope=$s AND reason=$r",
            ("$p", project), ("$s", scope), ("$r", reason));

    private static UsageAttempt Attempt(SqliteDataReader r) => new(r.Str("agent"), r.Str("id"), r.Json<AttemptStart>("start_json"),
        r.StrOrNull("finish_json") is { } json ? ParseJson<AttemptFinish>(json) : null, r["micro_usd"] as long?);

    private static UsageSession Session(SqliteDataReader r) => new(r.Str("agent"), r.Str("provider"), r.Str("session"),
        r["high_water"] as long?, r["context_tokens"] as long?);

    public Task<UsageAttempt?> FindAsync(string project, string id) =>
        db.FirstOrDefaultAsync("SELECT * FROM usage_attempts WHERE project_id=$p AND id=$id", Attempt, ("$p", project), ("$id", id));

    public Task<UsageAttempt?> OpenAsync(string project, string agent) =>
        db.FirstOrDefaultAsync("SELECT * FROM usage_attempts WHERE project_id=$p AND agent=$a AND finish_json IS NULL",
            Attempt, ("$p", project), ("$a", agent));

    public Task SaveAsync(string project, UsageAttempt a) => db.ExecuteAsync("""
        INSERT INTO usage_attempts VALUES ($p,$a,$id,$start,$finish,$at,$usd)
        ON CONFLICT(project_id,id) DO UPDATE SET finish_json=$finish,completed_at=$at,micro_usd=$usd
        """, ("$p", project), ("$a", a.Agent), ("$id", a.Id), ("$start", Json(a.Start)),
        ("$finish", a.Finish is null ? null : Json(a.Finish)), ("$at", DateOrNull(a.Finish?.CompletedAt)), ("$usd", a.MicroUsd));

    public Task<List<UsageAttempt>> WindowAsync(string project, DateTimeOffset since) =>
        db.QueryAsync("SELECT * FROM usage_attempts WHERE project_id=$p AND completed_at >= $at",
            Attempt, ("$p", project), ("$at", Date(since)));

    public Task<UsageSession?> SessionAsync(string project, string agent, string provider, string session) =>
        db.FirstOrDefaultAsync("SELECT * FROM usage_sessions WHERE project_id=$p AND agent=$a AND provider=$v AND session=$s",
            Session, ("$p", project), ("$a", agent), ("$v", provider), ("$s", session));

    public Task<List<UsageSession>> LatestAsync(string project) =>
        db.QueryAsync("SELECT * FROM usage_sessions WHERE project_id=$p AND latest=1", Session, ("$p", project));

    public async Task SaveSessionAsync(string project, UsageSession s)
    {
        await db.ExecuteAsync("""
            UPDATE usage_sessions SET latest=0 WHERE project_id=$p AND agent=$a AND latest=1;
            INSERT INTO usage_sessions VALUES ($p,$a,$v,$s,$h,$c,1)
            ON CONFLICT(project_id,agent,provider,session) DO UPDATE SET high_water=$h,context_tokens=$c,latest=1
            """, ("$p", project), ("$a", s.Agent), ("$v", s.Provider), ("$s", s.Session), ("$h", s.HighWater), ("$c", s.Context));
    }

    public Task RetireLatestAsync(string project, string agent) =>
        db.ExecuteAsync("UPDATE usage_sessions SET latest=0 WHERE project_id=$p AND agent=$a AND latest=1",
            ("$p", project), ("$a", agent));
}
