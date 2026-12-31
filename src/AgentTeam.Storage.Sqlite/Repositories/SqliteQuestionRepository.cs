using System.Globalization;
using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;
using static AgentTeam.Storage.Sqlite.SqliteValues;

namespace AgentTeam.Storage.Sqlite.Repositories;

/// <summary>
/// Open and expired questions, from the messages themselves (007 research R4; specs/012-answer-for-agent/data-model.md).
/// Replies are found through the `reply_to` index.
/// </summary>
internal sealed class SqliteQuestionRepository(SqliteDb db) : IQuestionRepository
{
    private const string ToHuman =
        "EXISTS (SELECT 1 FROM receipts r WHERE r.project_id = m.project_id AND r.message_id = m.id AND r.agent = $human)";

    /// <summary>
    /// The `+` is not a typo: without it SQLite compares with the text affinity of m.id, and the index
    /// ix_permissions_lead_question finds the project only, not the question.
    /// </summary>
    private const string BetweenAgents = $"""
        m.from_agent <> $human AND NOT {ToHuman}
            AND NOT EXISTS (SELECT 1 FROM permissions p
                WHERE p.project_id = m.project_id AND json_extract(p.permission_json, '$.leadQuestionId') = +m.id)
        """;

    /// <summary>The reply `a` is the asker's own expiry notice.</summary>
    private const string IsNotice = "(a.type = 'status' AND a.from_agent = m.from_agent AND a.body = $prefix || m.id || $suffix)";

    /// <summary>Nobody answered, no recipient replied, and it has not expired.</summary>
    internal const string OpenBetweenAgents =$"""
        FROM messages m
        WHERE m.project_id = $p AND m.type = 'question' AND (m.expires_at IS NULL OR m.expires_at > $now)
            AND NOT EXISTS (
                SELECT 1 FROM messages a
                WHERE a.project_id = m.project_id AND a.reply_to = m.id
                    AND (a.type = 'answer' OR {IsNotice}
                        OR EXISTS (SELECT 1 FROM receipts r WHERE r.project_id = m.project_id AND r.message_id = m.id
                            AND r.agent = substr(a.from_agent, 1, instr(a.from_agent || '@', '@') - 1))))
            AND {BetweenAgents}
        """;

    public async Task<IReadOnlyList<Message>> OpenToHumanAsync(string projectId, DateTimeOffset now) =>
        await db.QueryAsync($"""
            SELECT {SqliteMessageRepository.Columns} FROM messages m
            WHERE m.project_id = $p AND m.type = 'question' AND {ToHuman}
                AND (m.expires_at IS NULL OR m.expires_at > $now)
                AND NOT EXISTS (
                    SELECT 1 FROM messages a
                    WHERE a.project_id = m.project_id AND a.reply_to = m.id
                        AND ((a.type = 'answer' AND a.from_agent = $human) OR {IsNotice}))
            ORDER BY m.id
            """, SqliteMessageRepository.Map, [("$p", projectId), .. Common(now)]);

    public async Task<(IReadOnlyList<Message> Questions, int Older)> OpenBetweenAgentsAsync(string projectId, DateTimeOffset now,
        DateTimeOffset since)
    {
        (string, object?)[] values = [("$p", projectId), ("$since", Date(since)), .. Common(now)];
        var questions = await db.QueryAsync(
            $"SELECT {SqliteMessageRepository.Columns} {OpenBetweenAgents} AND m.created_at >= $since ORDER BY m.id", SqliteMessageRepository.Map, values);
        var older = await db.ScalarAsync($"SELECT COUNT(*) {OpenBetweenAgents} AND m.created_at < $since", values);
        return (questions, Convert.ToInt32(older, CultureInfo.InvariantCulture));
    }

    internal const string ExpiredToAnnounce = $"""
        SELECT {SqliteMessageRepository.Columns} FROM messages m
        WHERE m.type = 'question' AND m.expires_at IS NOT NULL AND m.expires_at <= $now
            AND NOT EXISTS (
                SELECT 1 FROM events e
                WHERE e.project_id = m.project_id AND e.kind = $closed AND e.subject_id = m.id)
            AND NOT EXISTS (
                SELECT 1 FROM messages a
                WHERE a.project_id = m.project_id AND a.reply_to = m.id
                    AND ({IsNotice} OR (a.type = 'answer'
                        AND CASE WHEN {ToHuman} THEN a.from_agent = $human ELSE a.created_at < m.expires_at END)))
            AND ({ToHuman} OR (m.created_at >= $since AND {BetweenAgents}))
        ORDER BY m.id
        """;

    public async Task<IReadOnlyList<Message>> ExpiredToAnnounceAsync(DateTimeOffset now, DateTimeOffset since) =>
        await db.QueryAsync(ExpiredToAnnounce, SqliteMessageRepository.Map,
            [("$since", Date(since)), ("$closed", EventKinds.QuestionClosed), .. Common(now)]);

    private static (string, object?)[] Common(DateTimeOffset now) =>
    [
        ("$now", Date(now)), ("$human", Names.HumanAgent), ("$prefix", ExpiryNotice.Prefix), ("$suffix", ExpiryNotice.Suffix),
    ];
}
