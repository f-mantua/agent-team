using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;
using Microsoft.Data.Sqlite;
using static AgentTeam.Storage.Sqlite.SqliteValues;

namespace AgentTeam.Storage.Sqlite.Repositories;

/// <summary>Task comments (task_comments table): append-only, the id (ULID) gives the order.</summary>
internal sealed class SqliteCommentRepository(SqliteDb db) : ICommentRepository
{
    private const string Columns = "project_id, id, task_id, author, body, message_id, created_at";

    public Task InsertAsync(TaskComment comment) =>
        db.ExecuteAsync($"""
            INSERT INTO task_comments ({Columns})
            VALUES ($p, $id, $task, $author, $body, $message, $created)
            """,
            ("$p", comment.ProjectId), ("$id", comment.Id), ("$task", comment.TaskId), ("$author", comment.Author),
            ("$body", comment.Body), ("$message", comment.MessageId), ("$created", Date(comment.CreatedAt)));

    public async Task<IReadOnlyList<TaskComment>> ListAsync(string projectId, string taskId) =>
        await db.QueryAsync($"""
            SELECT {Columns} FROM task_comments
            WHERE project_id = $p AND task_id = $task
            ORDER BY id
            """, Map, ("$p", projectId), ("$task", taskId));

    public async Task<IReadOnlyDictionary<string, int>> CountByTaskAsync(string projectId) =>
        (await db.QueryAsync("""
            SELECT task_id, COUNT(*) AS comments FROM task_comments
            WHERE project_id = $p
            GROUP BY task_id
            """, r => (Task: r.Str("task_id"), Count: r.Int("comments")), ("$p", projectId)))
            .ToDictionary(x => x.Task, x => x.Count, StringComparer.Ordinal);

    private static TaskComment Map(SqliteDataReader r) => new(
        r.Str("project_id"), r.Str("id"), r.Str("task_id"), r.Str("author"), r.Str("body"), r.StrOrNull("message_id"),
        r.Date("created_at"));
}
