using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Abstractions;

/// <summary>Wakes up whoever is waiting for messages (research.md R4). In-process, no DB polling.</summary>
public interface IInboxNotifier
{
    /// <summary>Task that completes on the next delivery to the agent (or on cancellation).</summary>
    Task WaitForSignalAsync(string projectId, string agent, CancellationToken ct);
    void Signal(string projectId, string agent);
    /// <summary>Number of open waits for the agent (for the "waiting" status).</summary>
    int ActiveWaiters(string projectId, string agent);
}

/// <summary>Receives newly recorded events (for the live view).</summary>
public interface IEventSink
{
    void Publish(TeamEvent teamEvent);
}

/// <summary>Generates and verifies agent session tokens (research.md R8).</summary>
public interface ITokenService
{
    string NewToken();
    string Hash(string token);
}

/// <summary>
/// A project's task board: where tasks live (provider: local in v1, github in v2).
/// The rules (transitions, notifications) live in TaskService; the board handles persistence.
/// </summary>
public interface ITaskBoard
{
    Contracts.BoardProvider Provider { get; }
    Task<BoardTask> CreateAsync(BoardTask draft, TaskHistoryEntry created, CancellationToken ct);
    Task<BoardTask?> GetAsync(string projectId, string idOrNumber, CancellationToken ct);
    Task<IReadOnlyList<BoardTask>> ListAsync(string projectId, TaskFilter filter, CancellationToken ct);
    Task<IReadOnlyList<TaskHistoryEntry>> HistoryAsync(string projectId, string taskId, CancellationToken ct);
    /// <summary>For each task, its last history entry that changed the status, keyed by task id.</summary>
    Task<IReadOnlyDictionary<string, TaskHistoryEntry>> LastStatusChangesAsync(string projectId, CancellationToken ct);
    /// <summary>Saves the new version if the current one is expectedVersion; otherwise returns false.</summary>
    Task<bool> UpdateAsync(BoardTask next, int expectedVersion, TaskHistoryEntry entry, CancellationToken ct);
}
