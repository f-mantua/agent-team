using AgentTeam.Contracts;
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
}
