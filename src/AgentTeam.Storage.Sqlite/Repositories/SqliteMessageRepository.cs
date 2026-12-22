using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;
using Microsoft.Data.Sqlite;
using static AgentTeam.Storage.Sqlite.SqliteValues;

namespace AgentTeam.Storage.Sqlite.Repositories;

/// <summary>Messages (append-only) and per-recipient receipts.</summary>
internal sealed class SqliteMessageRepository(SqliteDb db) : IMessageRepository
{
    private const string Columns =
        "m.project_id, m.id, m.from_agent, m.to_raw, m.recipients, m.type, m.thread, m.reply_to, m.priority, " +
        "m.body, m.refs, m.idempotency_key, m.created_at, m.protocol_version, m.expires_at";

    private const string ReceiptColumns = "r.project_id, r.message_id, r.agent, r.delivered_at, r.acked_at, r.no_wake";

    public async Task InsertAsync(Message message)
    {
        await db.ExecuteAsync("""
            INSERT INTO messages (project_id, id, protocol_version, from_agent, to_raw, recipients, type, thread,
                reply_to, priority, body, refs, idempotency_key, created_at, expires_at)
            VALUES ($p, $id, $pv, $from, $to, $recipients, $type, $thread, $reply, $priority, $body, $refs, $key, $created, $expires)
            """,
            ("$p", message.ProjectId), ("$id", message.Id), ("$pv", message.ProtocolVersion), ("$from", message.From),
            ("$to", Json(message.ToRaw)), ("$recipients", Json(message.Recipients)), ("$type", Enum(message.Type)),
            ("$thread", message.Thread), ("$reply", message.ReplyTo), ("$priority", Enum(message.Priority)),
            ("$body", message.Body), ("$refs", Json(message.Refs)), ("$key", message.IdempotencyKey),
            ("$created", Date(message.CreatedAt)), ("$expires", DateOrNull(message.ExpiresAt)));

        foreach (var agent in message.Recipients.Distinct(StringComparer.Ordinal))
        {
            await db.ExecuteAsync(
                "INSERT INTO receipts (project_id, message_id, agent, no_wake) VALUES ($p, $id, $agent, $quiet)",
                ("$p", message.ProjectId), ("$id", message.Id), ("$agent", agent), ("$quiet", message.NoWake));
        }
    }

    public Task<Message?> GetAsync(string projectId, string messageId) =>
        db.FirstOrDefaultAsync($"SELECT {Columns} FROM messages m WHERE m.project_id = $p AND m.id = $id", Map,
            ("$p", projectId), ("$id", messageId));

    public Task<Message?> FindByIdempotencyKeyAsync(string projectId, string from, string idempotencyKey) =>
        db.FirstOrDefaultAsync($"""
            SELECT {Columns} FROM messages m
            WHERE m.project_id = $p AND m.from_agent = $from AND m.idempotency_key = $key
            """, Map, ("$p", projectId), ("$from", from), ("$key", idempotencyKey));

    public async Task<IReadOnlyList<InboxItem>> ListForRecipientAsync(string projectId, string agent, bool unackedOnly) =>
        await db.QueryAsync($"""
            SELECT {Columns}, {ReceiptColumns}
            FROM receipts r JOIN messages m ON m.project_id = r.project_id AND m.id = r.message_id
            WHERE r.project_id = $p AND r.agent = $agent AND ($unacked = 0 OR r.acked_at IS NULL)
            ORDER BY m.id
            """, r => new InboxItem(Map(r), MapReceipt(r)),
            ("$p", projectId), ("$agent", agent), ("$unacked", unackedOnly ? 1 : 0));

    public async Task<int> CountUnackedAsync(string projectId, string agent) =>
        Convert.ToInt32(await db.ScalarAsync(
            "SELECT COUNT(*) FROM receipts WHERE project_id = $p AND agent = $agent AND acked_at IS NULL",
            ("$p", projectId), ("$agent", agent)), System.Globalization.CultureInfo.InvariantCulture);

    public async Task<IReadOnlyDictionary<string, int>> CountUnackedByAgentAsync(string projectId) =>
        (await db.QueryAsync("""
            SELECT agent, COUNT(*) AS unacked FROM receipts
            WHERE project_id = $p AND acked_at IS NULL
            GROUP BY agent
            """, r => (Agent: r.Str("agent"), Count: r.Int("unacked")), ("$p", projectId)))
            .ToDictionary(x => x.Agent, x => x.Count, StringComparer.Ordinal);

    public async Task MarkDeliveredAsync(string projectId, string agent, IReadOnlyList<string> messageIds, DateTimeOffset at)
    {
        foreach (var id in messageIds.Distinct(StringComparer.Ordinal))
        {
            await db.ExecuteAsync("""
                UPDATE receipts SET delivered_at = $at
                WHERE project_id = $p AND message_id = $id AND agent = $agent AND delivered_at IS NULL
                """, ("$p", projectId), ("$id", id), ("$agent", agent), ("$at", Date(at)));
        }
    }

    public async Task<IReadOnlyList<string>> AckAsync(string projectId, string agent, IReadOnlyList<string> messageIds, DateTimeOffset at)
    {
        var acked = new List<string>();
        foreach (var id in messageIds.Distinct(StringComparer.Ordinal))
        {
            var rows = await db.ExecuteAsync("""
                UPDATE receipts SET acked_at = $at, delivered_at = COALESCE(delivered_at, $at)
                WHERE project_id = $p AND message_id = $id AND agent = $agent AND acked_at IS NULL
                """, ("$p", projectId), ("$id", id), ("$agent", agent), ("$at", Date(at)));
            if (rows == 1)
            {
                acked.Add(id);
            }
        }
        return acked;
    }

    public async Task<IReadOnlyList<Receipt>> GetReceiptsAsync(string projectId, string messageId) =>
        await db.QueryAsync($"""
            SELECT {ReceiptColumns} FROM receipts r
            WHERE r.project_id = $p AND r.message_id = $id
            ORDER BY r.agent
            """, MapReceipt, ("$p", projectId), ("$id", messageId));

    public async Task<IReadOnlyList<Message>> ListThreadAsync(string projectId, string thread) =>
        await db.QueryAsync($"SELECT {Columns} FROM messages m WHERE m.project_id = $p AND m.thread = $thread ORDER BY m.id",
            Map, ("$p", projectId), ("$thread", thread));

    public async Task<IReadOnlyList<Message>> ListRepliesAsync(string projectId, string messageId) =>
        await db.QueryAsync($"SELECT {Columns} FROM messages m WHERE m.project_id = $p AND m.reply_to = $id ORDER BY m.id",
            Map, ("$p", projectId), ("$id", messageId));

    /// <summary>
    /// Open questions to the human (007 research R4): `question` messages whose recipients include `human`, not closed by an
    /// answer from `human` or by the asker's expiry notice replying to them (the `reply_to` index), and not past expires_at.
    /// </summary>
    public async Task<IReadOnlyList<Message>> OpenQuestionsToHumanAsync(string projectId, DateTimeOffset now) =>
        await db.QueryAsync($"""
            SELECT {Columns} FROM messages m
            WHERE m.project_id = $p AND m.type = 'question'
                AND EXISTS (SELECT 1 FROM receipts r WHERE r.project_id = m.project_id AND r.message_id = m.id AND r.agent = $human)
                AND (m.expires_at IS NULL OR m.expires_at > $now)
                AND NOT EXISTS (
                    SELECT 1 FROM messages a
                    WHERE a.project_id = m.project_id AND a.reply_to = m.id
                        AND ((a.type = 'answer' AND a.from_agent = $human)
                            OR (a.type = 'status' AND a.from_agent = m.from_agent
                                AND a.body = $prefix || m.id || $suffix)))
            ORDER BY m.id
            """, Map,
            ("$p", projectId), ("$human", Names.HumanAgent), ("$now", Date(now)),
            ("$prefix", ExpiryNotice.Prefix), ("$suffix", ExpiryNotice.Suffix));

    public async Task<IReadOnlyList<Message>> ExpiredQuestionsToAnnounceAsync(DateTimeOffset now) =>
        await db.QueryAsync($"""
            SELECT {Columns} FROM messages m
            WHERE m.type = 'question' AND m.expires_at IS NOT NULL AND m.expires_at <= $now
                AND EXISTS (SELECT 1 FROM receipts r WHERE r.project_id = m.project_id AND r.message_id = m.id AND r.agent = $human)
                AND NOT EXISTS (
                    SELECT 1 FROM messages a
                    WHERE a.project_id = m.project_id AND a.reply_to = m.id
                        AND ((a.type = 'answer' AND a.from_agent = $human)
                            OR (a.type = 'status' AND a.from_agent = m.from_agent
                                AND a.body = $prefix || m.id || $suffix)))
                AND NOT EXISTS (
                    SELECT 1 FROM events e
                    WHERE e.project_id = m.project_id AND e.kind = $closed AND e.subject_id = m.id)
            ORDER BY m.id
            """, Map,
            ("$now", Date(now)), ("$human", Names.HumanAgent), ("$closed", EventKinds.QuestionClosed),
            ("$prefix", ExpiryNotice.Prefix), ("$suffix", ExpiryNotice.Suffix));

    /// <summary>
    /// Newest first along the primary key (project_id, id); the agent filter uses the receipts primary key,
    /// task refs are matched inside the refs JSON.
    /// </summary>
    public async Task<IReadOnlyList<Message>> QueryAsync(string projectId, MessageFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var byTask = filter.TaskRefs is not null || filter.TaskThread is not null;
        return await db.QueryAsync($"""
            SELECT {Columns} FROM messages m
            WHERE m.project_id = $p
                AND ($agent IS NULL OR m.from_agent = $address OR EXISTS (
                    SELECT 1 FROM receipts r WHERE r.project_id = m.project_id AND r.message_id = m.id AND r.agent = $agent))
                AND ($thread IS NULL OR m.thread = $thread)
                AND ($type IS NULL OR m.type = $type)
                AND ($byTask = 0 OR m.thread = $taskThread OR EXISTS (
                    SELECT 1 FROM json_each(m.refs) j
                    WHERE json_extract(j.value, '$.kind') = 'task'
                        AND json_extract(j.value, '$.value') IN (SELECT value FROM json_each($taskRefs))))
                AND ($before IS NULL OR m.id < $before)
            ORDER BY m.id DESC
            LIMIT $limit
            """, Map,
            ("$p", projectId), ("$agent", filter.Agent), ("$address", filter.AgentAddress ?? filter.Agent),
            ("$thread", filter.Thread), ("$type", EnumOrNull(filter.Type)), ("$byTask", byTask ? 1 : 0),
            ("$taskThread", filter.TaskThread), ("$taskRefs", Json(filter.TaskRefs ?? [])), ("$before", filter.Before),
            ("$limit", Math.Max(filter.Limit, 0)));
    }

    private static Message Map(SqliteDataReader r) => new(
        r.Str("id"), r.Str("project_id"), r.Str("from_agent"), r.Json<List<string>>("to_raw"),
        r.Json<List<string>>("recipients"), r.Enum<MessageType>("type"), r.Str("thread"), r.StrOrNull("reply_to"),
        r.Enum<Priority>("priority"), r.Str("body"), r.Json<List<MessageRef>>("refs"), r.StrOrNull("idempotency_key"),
        r.Date("created_at"))
    {
        ProtocolVersion = r.Str("protocol_version"),
        ExpiresAt = r.DateOrNull("expires_at"),
    };

    private static Receipt MapReceipt(SqliteDataReader r) => new(
        r.Str("project_id"), r.Str("message_id"), r.Str("agent"), r.DateOrNull("delivered_at"), r.DateOrNull("acked_at"), r.Int("no_wake") != 0);
}
