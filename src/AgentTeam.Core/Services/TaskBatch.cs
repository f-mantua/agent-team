using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>One change to several tasks, all or nothing, that keeps their state (specs/011-task-pull-requests).</summary>
internal static class TaskBatch
{
    public const int MaxTasks = 50;

    /// <summary>Throws validation_error on the field tasks unless there are 1 to <see cref="MaxTasks"/>.</summary>
    public static void Check(IReadOnlyList<string>? tasks)
    {
        if (tasks is not { Count: >= 1 and <= MaxTasks })
        {
            throw TeamException.Validation($"Name 1 to {MaxTasks} tasks.", ("field", "tasks"));
        }
    }

    /// <summary>
    /// Inside a write: applies the change to each task. <paramref name="change"/> returns the reason for the history, or
    /// null when the task was already as wanted: then nothing is recorded. An error stops the write, so no task changes.
    /// </summary>
    /// <returns>The events to publish after the write.</returns>
    public static async Task<IReadOnlyList<TeamEvent>> ApplyAsync(IStoreSession s, EventService events, DateTimeOffset now, Agent caller,
        IReadOnlyList<string> tasks, Func<BoardTask, Task<string?>> change)
    {
        var recorded = new List<TeamEvent>();
        foreach (var number in tasks.Select(t => t ?? ""))
        {
            var task = await s.FindTaskAsync(caller.ProjectId, number) ?? throw TaskService.NotFound(number);
            if (await change(task) is { } reason)
            {
                await s.Tasks.AddHistoryAsync(new TaskHistoryEntry(caller.ProjectId, task.Id, now, caller.Name,
                    task.Status, task.Status, task.Assignee, reason));
                recorded.Add(await events.RecordTaskAsync(s, caller.Name, EventKinds.TaskUpdated, task));
            }
        }
        return recorded;
    }
}
