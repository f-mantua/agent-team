using System.Globalization;
using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;
using Microsoft.Data.Sqlite;
using static AgentTeam.Storage.Sqlite.SqliteValues;

namespace AgentTeam.Storage.Sqlite.Repositories;

/// <summary>Board tasks with dependencies (task_dependencies table, ordered) and history.</summary>
internal sealed class SqliteTaskRepository(SqliteDb db) : ITaskRepository
{
    private const string Columns =
        "project_id, id, number, title, description, status, status_before_blocked, assignee, team, created_by, " +
        "refs, external_id, external_url, version, created_at, updated_at, released_at";

    public async Task<int> NextNumberAsync(string projectId) =>
        Convert.ToInt32(await db.ScalarAsync("SELECT COALESCE(MAX(number), 0) + 1 FROM tasks WHERE project_id = $p",
            ("$p", projectId)), CultureInfo.InvariantCulture);

    public async Task InsertAsync(BoardTask task)
    {
        await db.ExecuteAsync($"""
            INSERT INTO tasks ({Columns})
            VALUES ($p, $id, $number, $title, $description, $status, $before, $assignee, $team, $createdBy,
                $refs, $externalId, $externalUrl, $version, $created, $updated, $released)
            """, Params(task));
        await InsertDependenciesAsync(task);
    }

    /// <summary>
    /// Optimistic concurrency: the row changes only if the stored version is expectedVersion
    /// (together with serialized writes this makes the claim atomic, data-model.md Task).
    /// </summary>
    public async Task<bool> UpdateAsync(BoardTask task, int expectedVersion)
    {
        var rows = await db.ExecuteAsync("""
            UPDATE tasks SET number = $number, title = $title, description = $description, status = $status,
                status_before_blocked = $before, assignee = $assignee, team = $team, created_by = $createdBy,
                refs = $refs, external_id = $externalId, external_url = $externalUrl, version = $version,
                created_at = $created, updated_at = $updated, released_at = $released
            WHERE project_id = $p AND id = $id AND version = $expected
            """, [.. Params(task), ("$expected", expectedVersion)]);
        if (rows != 1)
        {
            return false;
        }
        await db.ExecuteAsync("DELETE FROM task_dependencies WHERE project_id = $p AND task_id = $id",
            ("$p", task.ProjectId), ("$id", task.Id));
        await InsertDependenciesAsync(task);
        return true;
    }

    public async Task<BoardTask?> GetAsync(string projectId, string taskId) =>
        await WithDependenciesAsync(projectId,
            await db.FirstOrDefaultAsync($"SELECT {Columns} FROM tasks WHERE project_id = $p AND id = $id", Map,
                ("$p", projectId), ("$id", taskId)));

    public async Task<BoardTask?> GetByNumberAsync(string projectId, int number) =>
        await WithDependenciesAsync(projectId,
            await db.FirstOrDefaultAsync($"SELECT {Columns} FROM tasks WHERE project_id = $p AND number = $n", Map,
                ("$p", projectId), ("$n", number)));

    public async Task<IReadOnlyList<BoardTask>> ListAsync(string projectId, TaskFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var tasks = await db.QueryAsync($"""
            SELECT {Columns} FROM tasks
            WHERE project_id = $p
                AND ($status IS NULL OR status = $status)
                AND ($assignee IS NULL OR assignee = $assignee)
                AND ($team IS NULL OR team = $team)
            ORDER BY number
            """, Map, ("$p", projectId), ("$status", EnumOrNull(filter.Status)), ("$assignee", filter.Assignee),
            ("$team", filter.Team));
        if (tasks.Count == 0)
        {
            return tasks;
        }

        var dependencies = (await db.QueryAsync("""
                SELECT task_id, depends_on_id FROM task_dependencies
                WHERE project_id = $p
                ORDER BY task_id, position
                """, r => (TaskId: r.Str("task_id"), DependsOn: r.Str("depends_on_id")), ("$p", projectId)))
            .ToLookup(d => d.TaskId, d => d.DependsOn, StringComparer.Ordinal);
        return [.. tasks.Select(t => t with { DependsOn = [.. dependencies[t.Id]] })];
    }

    public Task AddHistoryAsync(TaskHistoryEntry entry) =>
        db.ExecuteAsync("""
            INSERT INTO task_history (project_id, task_id, at, actor, from_status, to_status, assignee, reason)
            VALUES ($p, $task, $at, $actor, $from, $to, $assignee, $reason)
            """,
            ("$p", entry.ProjectId), ("$task", entry.TaskId), ("$at", Date(entry.At)), ("$actor", entry.Actor),
            ("$from", EnumOrNull(entry.FromStatus)), ("$to", Enum(entry.ToStatus)), ("$assignee", entry.Assignee),
            ("$reason", entry.Reason));

    public async Task<IReadOnlyList<TaskHistoryEntry>> ListHistoryAsync(string projectId, string taskId) =>
        await db.QueryAsync("""
            SELECT project_id, task_id, at, actor, from_status, to_status, assignee, reason FROM task_history
            WHERE project_id = $p AND task_id = $task
            ORDER BY seq
            """, MapHistory, ("$p", projectId), ("$task", taskId));

    public async Task<IReadOnlyDictionary<string, TaskHistoryEntry>> ListLastStatusChangesAsync(string projectId) =>
        (await db.QueryAsync("""
            SELECT h.project_id, h.task_id, h.at, h.actor, h.from_status, h.to_status, h.assignee, h.reason
            FROM task_history h
            WHERE h.project_id = $p AND h.seq = (
                SELECT MAX(x.seq) FROM task_history x
                WHERE x.project_id = h.project_id AND x.task_id = h.task_id
                    AND (x.from_status IS NULL OR x.from_status <> x.to_status))
            """, MapHistory, ("$p", projectId)))
            .ToDictionary(h => h.TaskId, StringComparer.Ordinal);

    private static TaskHistoryEntry MapHistory(SqliteDataReader r) => new(
        r.Str("project_id"), r.Str("task_id"), r.Date("at"), r.Str("actor"), r.EnumOrNull<TaskState>("from_status"),
        r.Enum<TaskState>("to_status"), r.StrOrNull("assignee"), r.StrOrNull("reason"));

    private async Task InsertDependenciesAsync(BoardTask task)
    {
        var position = 0;
        foreach (var dependsOn in task.DependsOn.Distinct(StringComparer.Ordinal))
        {
            await db.ExecuteAsync("""
                INSERT INTO task_dependencies (project_id, task_id, depends_on_id, position)
                VALUES ($p, $task, $dep, $pos)
                """, ("$p", task.ProjectId), ("$task", task.Id), ("$dep", dependsOn), ("$pos", position++));
        }
    }

    private async Task<BoardTask?> WithDependenciesAsync(string projectId, BoardTask? task)
    {
        if (task is null)
        {
            return null;
        }
        var dependencies = await db.QueryAsync("""
            SELECT depends_on_id FROM task_dependencies
            WHERE project_id = $p AND task_id = $task
            ORDER BY position
            """, r => r.Str("depends_on_id"), ("$p", projectId), ("$task", task.Id));
        return task with { DependsOn = dependencies };
    }

    private static (string, object?)[] Params(BoardTask t) =>
    [
        ("$p", t.ProjectId), ("$id", t.Id), ("$number", t.Number), ("$title", t.Title), ("$description", t.Description),
        ("$status", Enum(t.Status)), ("$before", EnumOrNull(t.StatusBeforeBlocked)), ("$assignee", t.Assignee),
        ("$team", t.Team), ("$createdBy", t.CreatedBy), ("$refs", Json(t.Refs)), ("$externalId", t.ExternalId),
        ("$externalUrl", t.ExternalUrl), ("$version", t.Version), ("$created", Date(t.CreatedAt)),
        ("$updated", Date(t.UpdatedAt)), ("$released", DateOrNull(t.ReleasedAt)),
    ];

    // DependsOn is loaded separately from task_dependencies.
    private static BoardTask Map(SqliteDataReader r) => new(
        r.Str("id"), r.Str("project_id"), r.Int("number"), r.Str("title"), r.Str("description"),
        r.Enum<TaskState>("status"), r.EnumOrNull<TaskState>("status_before_blocked"), r.StrOrNull("assignee"),
        r.StrOrNull("team"), r.Str("created_by"), [], r.Json<List<MessageRef>>("refs"), r.StrOrNull("external_id"),
        r.StrOrNull("external_url"), r.Int("version"), r.Date("created_at"), r.Date("updated_at"))
    {
        ReleasedAt = r.DateOrNull("released_at"),
    };
}
