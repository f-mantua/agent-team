using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>Marks tasks in done as Released (specs/011-task-pull-requests FR-025).</summary>
public sealed class ReleaseService(ITeamStore store, TimeProvider time, EventService events)
{
    /// <summary>
    /// Releases every task, or none. A task that is already released keeps its mark. It is in the history, without a
    /// change of state or a message.
    /// </summary>
    public async Task<IReadOnlyList<TaskDto>> ReleaseAsync(Agent caller, ReleaseTasksRequest request, CancellationToken ct = default)
    {
        TaskBatch.Check(request.Tasks);
        var (released, recorded) = await store.WriteAsync(async s =>
        {
            var changes = await s.Tasks.ListLastStatusChangesAsync(caller.ProjectId);
            var linked = await ProjectPullRequests.LoadAsync(s, caller.ProjectId);
            var now = time.GetUtcNow();
            var ids = new List<string>();
            var changed = await TaskBatch.ApplyAsync(s, events, now, caller, request.Tasks, async task =>
            {
                ids.Add(task.Id);
                return await MarkAsync(s, task, changes.GetValueOrDefault(task.Id), now) ? "released by hand" : null;
            });
            var result = new List<TaskDto>();
            foreach (var id in ids.Distinct(StringComparer.Ordinal))
            {
                var task = (await s.Tasks.GetAsync(caller.ProjectId, id))!;
                result.Add(linked.AddTo(TaskService.ToDto(task, changes.GetValueOrDefault(id))));
            }
            return (result, changed);
        }, ct);
        events.Publish(recorded);
        return released;
    }

    /// <summary>False when the task is already released.</summary>
    private static async Task<bool> MarkAsync(IStoreSession s, BoardTask task, TaskHistoryEntry? lastStatusChange, DateTimeOffset now)
    {
        if (task.Status != TaskState.Done)
        {
            var state = task.Status.ToString().ToLowerInvariant();
            throw TeamException.Conflict(ErrorCodes.InvalidTransition,
                $"{task.DisplayNumber} is in {state}: only a task in done can be released.", ("task", task.DisplayNumber), ("from", state));
        }
        if (TaskRelease.ReleasedAt(task, lastStatusChange) is not null)
        {
            return false;
        }
        // Writes are serialized and the task was read inside this one: its version cannot have changed.
        await s.Tasks.UpdateAsync(task with { ReleasedAt = now, Version = task.Version + 1, UpdatedAt = now }, task.Version);
        return true;
    }
}
