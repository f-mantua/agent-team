using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>The mark Released on a task in done (specs/011-task-pull-requests/data-model.md Task).</summary>
internal static class TaskRelease
{
    /// <summary>
    /// When the task was released, or null if it is not. A mark older than the last change of state does not count: an
    /// older server reopens a task without removing a mark it does not know.
    /// </summary>
    public static DateTimeOffset? ReleasedAt(BoardTask task, TaskHistoryEntry? lastStatusChange) =>
        task.Status == TaskState.Done && task.ReleasedAt >= (lastStatusChange?.At ?? task.CreatedAt) ? task.ReleasedAt : null;

    /// <summary>Inside the write that read the task: puts it in done with the mark. The caller records the history.</summary>
    public static async Task<BoardTask> MarkAsync(IStoreSession s, BoardTask task, DateTimeOffset now)
    {
        var next = task with { Status = TaskState.Done, ReleasedAt = now, Version = task.Version + 1, UpdatedAt = now };
        // Writes are serialized and the task was read inside this one: its version cannot have changed.
        await s.Tasks.UpdateAsync(next, task.Version);
        return next;
    }
}
