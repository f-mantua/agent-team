using System.Globalization;
using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using Microsoft.Data.Sqlite;
using static AgentTeam.Storage.Sqlite.SqliteValues;

namespace AgentTeam.Storage.Sqlite.Repositories;

/// <summary>Runner log lines and turns (runner_log_lines, runner_turns; 0004_board_v2.sql).</summary>
internal sealed class SqliteRunnerLogRepository(SqliteDb db) : IRunnerLogRepository
{
    public async Task<IReadOnlyList<RunnerLogLineDto>> AppendLinesAsync(string projectId, string agent,
        IReadOnlyList<RunnerLogLineDto> lines, int keep)
    {
        if (lines.Count == 0)
        {
            return [];
        }
        // Sequence numbers only grow: the next one is above the highest ever stored for the agent (deleted rows included
        // only through the trim below, which keeps the newest, so MAX(seq) is always the last one given).
        var last = await db.ScalarAsync("SELECT COALESCE(MAX(seq), 0) FROM runner_log_lines WHERE project_id = $p AND agent = $a",
            ("$p", projectId), ("$a", agent));
        var seq = Convert.ToInt64(last, CultureInfo.InvariantCulture);
        var stored = new List<RunnerLogLineDto>(lines.Count);
        foreach (var line in lines)
        {
            seq++;
            await db.ExecuteAsync("""
                INSERT INTO runner_log_lines (project_id, agent, seq, at, turn, kind, text)
                VALUES ($p, $a, $seq, $at, $turn, $kind, $text)
                """,
                ("$p", projectId), ("$a", agent), ("$seq", seq), ("$at", Date(line.At)),
                ("$turn", line.Turn), ("$kind", Enum(line.Kind)), ("$text", line.Text));
            stored.Add(line with { Seq = seq });
        }
        await db.ExecuteAsync("""
            DELETE FROM runner_log_lines WHERE project_id = $p AND agent = $a AND seq <= $cut
            """, ("$p", projectId), ("$a", agent), ("$cut", seq - keep));
        return stored;
    }

    public async Task<IReadOnlyList<RunnerLogLineDto>> ListLinesAsync(string projectId, string agent, long after, int limit) =>
        await db.QueryAsync("""
            SELECT seq, at, turn, kind, text FROM runner_log_lines
            WHERE project_id = $p AND agent = $a AND seq > $after
            ORDER BY seq
            LIMIT $limit
            """, MapLine, ("$p", projectId), ("$a", agent), ("$after", after), ("$limit", limit));

    public async Task UpsertTurnsAsync(string projectId, string agent, DateTimeOffset runnerStartedAt,
        IReadOnlyList<RunnerTurnDto> turns, int keep)
    {
        foreach (var t in turns)
        {
            await db.ExecuteAsync("""
                INSERT OR REPLACE INTO runner_turns
                    (project_id, agent, runner_started_at, turn, started_at, ended_at, outcome, exit_code, cost_usd)
                VALUES ($p, $a, $life, $turn, $started, $ended, $outcome, $exit, $cost)
                """,
                ("$p", projectId), ("$a", agent), ("$life", Date(runnerStartedAt)), ("$turn", t.Turn),
                ("$started", Date(t.StartedAt)), ("$ended", DateOrNull(t.EndedAt)), ("$outcome", OrNull(t.Outcome)),
                ("$exit", t.ExitCode), ("$cost", t.CostUsd?.ToString(CultureInfo.InvariantCulture)));
        }
        await db.ExecuteAsync("""
            DELETE FROM runner_turns
            WHERE project_id = $p AND agent = $a AND rowid NOT IN (
                SELECT rowid FROM runner_turns WHERE project_id = $p AND agent = $a
                ORDER BY started_at DESC, runner_started_at DESC, turn DESC LIMIT $keep)
            """, ("$p", projectId), ("$a", agent), ("$keep", keep));
    }

    public async Task<IReadOnlyList<RunnerTurnDto>> ListTurnsAsync(string projectId, string agent, int limit) =>
        await db.QueryAsync("""
            SELECT runner_started_at, turn, started_at, ended_at, outcome, exit_code, cost_usd FROM runner_turns
            WHERE project_id = $p AND agent = $a
            ORDER BY started_at DESC, runner_started_at DESC, turn DESC
            LIMIT $limit
            """, MapTurn, ("$p", projectId), ("$a", agent), ("$limit", limit));

    public async Task<bool> HasAnyAsync(string projectId, string agent) =>
        await db.ScalarAsync("""
            SELECT EXISTS (SELECT 1 FROM runner_log_lines WHERE project_id = $p AND agent = $a)
                OR EXISTS (SELECT 1 FROM runner_turns WHERE project_id = $p AND agent = $a)
            """, ("$p", projectId), ("$a", agent)) is long n && n == 1;

    private static RunnerLogLineDto MapLine(SqliteDataReader r) => new()
    {
        Seq = r.GetInt64(r.GetOrdinal("seq")),
        At = r.Date("at"),
        Turn = r.IsDBNull(r.GetOrdinal("turn")) ? null : r.GetInt32(r.GetOrdinal("turn")),
        Kind = r.Enum<RunnerLogKind>("kind"),
        Text = r.Str("text"),
    };

    private static RunnerTurnDto MapTurn(SqliteDataReader r) => new()
    {
        RunnerStartedAt = r.Date("runner_started_at"),
        Turn = r.Int("turn"),
        StartedAt = r.Date("started_at"),
        EndedAt = r.DateOrNull("ended_at"),
        Outcome = r.StrOrNull("outcome"),
        ExitCode = r.IsDBNull(r.GetOrdinal("exit_code")) ? null : r.GetInt32(r.GetOrdinal("exit_code")),
        CostUsd = r.StrOrNull("cost_usd") is { } c ? decimal.Parse(c, CultureInfo.InvariantCulture) : null,
    };
}
