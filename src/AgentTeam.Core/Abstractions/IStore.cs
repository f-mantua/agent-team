using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Abstractions;

/// <summary>
/// Data access. Each <see cref="WriteAsync{T}"/> is an atomic transaction, serialized
/// with respect to other writes; if the delegate throws, no change is applied.
/// </summary>
public interface ITeamStore
{
    Task<T> ReadAsync<T>(Func<IStoreSession, Task<T>> work, CancellationToken ct = default);
    Task<T> WriteAsync<T>(Func<IStoreSession, Task<T>> work, CancellationToken ct = default);
}

public interface IStoreSession
{
    IProjectRepository Projects { get; }
    ITeamRepository Teams { get; }
    IAgentRepository Agents { get; }
    IMessageRepository Messages { get; }
    ITaskRepository Tasks { get; }
    IContractRepository Contracts { get; }
    IReservationRepository Reservations { get; }
    IEventRepository Events { get; }
    ICommentRepository Comments { get; }
}

/// <summary>The only area without ProjectId in read methods: lists and looks up the instance's projects.</summary>
public interface IProjectRepository
{
    Task InsertAsync(Project project);
    Task UpdateAsync(Project project);
    Task<Project?> GetAsync(string projectId);
    /// <summary>Case-insensitive lookup by name.</summary>
    Task<Project?> FindByNameAsync(string name);
    Task<IReadOnlyList<Project>> ListAsync();
}

public interface ITeamRepository
{
    Task InsertAsync(Team team);
    Task UpdateAsync(Team team);
    Task<Team?> GetAsync(string projectId, string name);
    Task<IReadOnlyList<Team>> ListAsync(string projectId);
}

public interface IAgentRepository
{
    Task InsertAsync(Agent agent);
    Task UpdateAsync(Agent agent);
    Task<Agent?> GetAsync(string projectId, string name);
    Task<IReadOnlyList<Agent>> ListAsync(string projectId, string? team = null);
    /// <summary>Registers one more session token for the agent (MCP and CLI may each have one).
    /// <see cref="InsertAsync"/> also registers the agent's TokenHash as the first token.</summary>
    Task AddTokenAsync(string projectId, string agent, string tokenHash, DateTimeOffset at, TokenKind kind = TokenKind.Session);
    /// <summary>Revokes the agent's tokens of the given kind (all of them if null).</summary>
    Task RevokeTokensAsync(string projectId, string agent, TokenKind? kind = null);
    /// <summary>The agent that owns any one of its session tokens.</summary>
    Task<Agent?> FindByTokenHashAsync(string projectId, string tokenHash);
    /// <summary>
    /// For authentication only: finds the project a token belongs to, to tell
    /// forbidden_project from unauthorized. Returns no agent data.
    /// </summary>
    Task<string?> FindProjectOfTokenAsync(string tokenHash);
}

public sealed record InboxItem(Message Message, Receipt Receipt);

public interface IMessageRepository
{
    /// <summary>Inserts the message and an empty receipt for each recipient in Recipients.</summary>
    Task InsertAsync(Message message);
    Task<Message?> GetAsync(string projectId, string messageId);
    Task<Message?> FindByIdempotencyKeyAsync(string projectId, string from, string idempotencyKey);
    /// <summary>Messages addressed to the agent, with its receipt (unordered: the Core decides the order).</summary>
    Task<IReadOnlyList<InboxItem>> ListForRecipientAsync(string projectId, string agent, bool unackedOnly);
    Task<int> CountUnackedAsync(string projectId, string agent);
    /// <summary>Unacknowledged receipts per agent of the project (agents with none are left out).</summary>
    Task<IReadOnlyDictionary<string, int>> CountUnackedByAgentAsync(string projectId);
    Task MarkDeliveredAsync(string projectId, string agent, IReadOnlyList<string> messageIds, DateTimeOffset at);
    /// <summary>Returns the ids actually acknowledged now (excluding those already acknowledged or not owned).</summary>
    Task<IReadOnlyList<string>> AckAsync(string projectId, string agent, IReadOnlyList<string> messageIds, DateTimeOffset at);
    Task<IReadOnlyList<Receipt>> GetReceiptsAsync(string projectId, string messageId);
    /// <summary>Messages of the thread, in id order.</summary>
    Task<IReadOnlyList<Message>> ListThreadAsync(string projectId, string thread);
    /// <summary>Messages replying to a given message, in id order.</summary>
    Task<IReadOnlyList<Message>> ListRepliesAsync(string projectId, string messageId);
}

public sealed record TaskFilter(TaskState? Status = null, string? Assignee = null, string? Team = null);

public interface ITaskRepository
{
    Task<int> NextNumberAsync(string projectId);
    Task InsertAsync(BoardTask task);
    /// <summary>Updates only if the stored version is expectedVersion; returns false otherwise.</summary>
    Task<bool> UpdateAsync(BoardTask task, int expectedVersion);
    Task<BoardTask?> GetAsync(string projectId, string taskId);
    Task<BoardTask?> GetByNumberAsync(string projectId, int number);
    Task<IReadOnlyList<BoardTask>> ListAsync(string projectId, TaskFilter filter);
    Task AddHistoryAsync(TaskHistoryEntry entry);
    Task<IReadOnlyList<TaskHistoryEntry>> ListHistoryAsync(string projectId, string taskId);
    /// <summary>
    /// For each task of the project, its last history entry that changed the status (creation included),
    /// keyed by task id (data-model.md Task.statusChangedAt, Task.blockedReason).
    /// </summary>
    Task<IReadOnlyDictionary<string, TaskHistoryEntry>> ListLastStatusChangesAsync(string projectId);
}

public interface IContractRepository
{
    Task InsertAsync(Contract contract);
    Task UpdateAsync(Contract contract);
    Task<Contract?> GetAsync(string projectId, string name);
    Task<IReadOnlyList<Contract>> ListAsync(string projectId);
    Task InsertVersionAsync(ContractVersion version);
    Task<ContractVersion?> GetVersionAsync(string projectId, string name, int version);
    Task SubscribeAsync(string projectId, string name, string agent, DateTimeOffset at);
    Task UnsubscribeAsync(string projectId, string name, string agent);
    Task<IReadOnlyList<string>> ListSubscribersAsync(string projectId, string name);
}

public interface IReservationRepository
{
    Task InsertAsync(FileReservation reservation);
    Task UpdateAsync(FileReservation reservation);
    Task<FileReservation?> GetAsync(string projectId, string id);
    Task<IReadOnlyList<FileReservation>> ListActiveAsync(string projectId, DateTimeOffset now);
}

/// <summary>Task comments: append-only (no update or delete), ordered by id.</summary>
public interface ICommentRepository
{
    Task InsertAsync(TaskComment comment);
    /// <summary>Comments of the task, in id (= chronological) order.</summary>
    Task<IReadOnlyList<TaskComment>> ListAsync(string projectId, string taskId);
}

public interface IEventRepository
{
    Task InsertAsync(TeamEvent teamEvent);
    /// <summary>Events with id greater than afterId (all if null), in id order.</summary>
    Task<IReadOnlyList<TeamEvent>> ListAsync(string projectId, string? afterId, int limit);
    /// <summary>Id of the project's latest event (null if none).</summary>
    Task<string?> LastIdAsync(string projectId);
}
