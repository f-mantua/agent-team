using AgentTeam.Core.Abstractions;

namespace AgentTeam.TestSupport;

public static class ReleasedTasks
{
    /// <summary>Stores the mark Released on a task as it is, without checking its state.</summary>
    public static Task<bool> MarkReleasedAsync(this ITeamStore store, string projectId, int number, DateTimeOffset at) =>
        store.WriteAsync(async s =>
        {
            var task = (await s.Tasks.GetByNumberAsync(projectId, number))!;
            return await s.Tasks.UpdateAsync(task with { ReleasedAt = at, Version = task.Version + 1 }, task.Version);
        });
}
