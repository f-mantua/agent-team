using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Boards;

/// <summary>Local board: tasks live in the instance's store.</summary>
public sealed class LocalTaskBoard(ITeamStore store) : ITaskBoard
{
    public BoardProvider Provider => BoardProvider.Local;

    public Task<BoardTask> CreateAsync(BoardTask draft, TaskHistoryEntry created, CancellationToken ct) =>
        store.WriteAsync(async s =>
        {
            var task = draft with { Number = await s.Tasks.NextNumberAsync(draft.ProjectId) };
            await s.Tasks.InsertAsync(task);
            await s.Tasks.AddHistoryAsync(created with { TaskId = task.Id });
            return task;
        }, ct);

    public Task<BoardTask?> GetAsync(string projectId, string idOrNumber, CancellationToken ct) =>
        store.ReadAsync(async s =>
            TryParseNumber(idOrNumber, out var n)
                ? await s.Tasks.GetByNumberAsync(projectId, n)
                : await s.Tasks.GetAsync(projectId, idOrNumber), ct);

    public Task<IReadOnlyList<BoardTask>> ListAsync(string projectId, TaskFilter filter, CancellationToken ct) =>
        store.ReadAsync(s => s.Tasks.ListAsync(projectId, filter), ct);

    public Task<IReadOnlyList<TaskHistoryEntry>> HistoryAsync(string projectId, string taskId, CancellationToken ct) =>
        store.ReadAsync(s => s.Tasks.ListHistoryAsync(projectId, taskId), ct);

    public Task<IReadOnlyDictionary<string, TaskHistoryEntry>> LastStatusChangesAsync(string projectId, CancellationToken ct) =>
        store.ReadAsync(s => s.Tasks.ListLastStatusChangesAsync(projectId), ct);

    public Task<bool> UpdateAsync(BoardTask next, int expectedVersion, TaskHistoryEntry entry, CancellationToken ct) =>
        store.WriteAsync(async s =>
        {
            if (!await s.Tasks.UpdateAsync(next, expectedVersion))
            {
                return false;
            }
            await s.Tasks.AddHistoryAsync(entry);
            return true;
        }, ct);

    /// <summary>Accepts "T-12", "t-12" or "12".</summary>
    public static bool TryParseNumber(string value, out int number)
    {
        var v = value.Trim();
        if (v.StartsWith("T-", StringComparison.OrdinalIgnoreCase))
        {
            v = v[2..];
        }
        return int.TryParse(v, out number) && number > 0;
    }
}
