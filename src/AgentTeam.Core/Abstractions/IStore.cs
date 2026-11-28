using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Abstractions;

/// <summary>
/// Accesso ai dati. Ogni <see cref="WriteAsync{T}"/> è una transazione atomica e serializzata
/// rispetto alle altre scritture; se il delegato lancia, nessuna modifica viene applicata.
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
}

/// <summary>Unica area senza ProjectId nei metodi di lettura: elenca e cerca progetti dell'istanza.</summary>
public interface IProjectRepository
{
    Task InsertAsync(Project project);
    Task UpdateAsync(Project project);
    Task<Project?> GetAsync(string projectId);
    /// <summary>Ricerca case-insensitive per nome.</summary>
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
    /// <summary>Registra un token di sessione in più per l'agente (MCP e CLI possono averne uno ciascuno).
    /// Anche <see cref="InsertAsync"/> registra il TokenHash dell'agente come primo token.</summary>
    Task AddTokenAsync(string projectId, string agent, string tokenHash, DateTimeOffset at);
    /// <summary>Revoca tutti i token di sessione dell'agente.</summary>
    Task RevokeTokensAsync(string projectId, string agent);
    /// <summary>Agente a cui appartiene uno qualsiasi dei suoi token di sessione.</summary>
    Task<Agent?> FindByTokenHashAsync(string projectId, string tokenHash);
    /// <summary>
    /// Solo per l'autenticazione: trova il progetto a cui appartiene un token, per distinguere
    /// forbidden_project da unauthorized. Non restituisce dati dell'agente.
    /// </summary>
    Task<string?> FindProjectOfTokenAsync(string tokenHash);
}

public sealed record InboxItem(Message Message, Receipt Receipt);

public interface IMessageRepository
{
    /// <summary>Inserisce il messaggio e una ricevuta vuota per ogni destinatario in Recipients.</summary>
    Task InsertAsync(Message message);
    Task<Message?> GetAsync(string projectId, string messageId);
    Task<Message?> FindByIdempotencyKeyAsync(string projectId, string from, string idempotencyKey);
    /// <summary>Messaggi destinati all'agente con la sua ricevuta (non ordinati: l'ordine lo decide il Core).</summary>
    Task<IReadOnlyList<InboxItem>> ListForRecipientAsync(string projectId, string agent, bool unackedOnly);
    Task<int> CountUnackedAsync(string projectId, string agent);
    Task MarkDeliveredAsync(string projectId, string agent, IReadOnlyList<string> messageIds, DateTimeOffset at);
    /// <summary>Restituisce gli id effettivamente confermati ora (esclusi quelli già confermati o non propri).</summary>
    Task<IReadOnlyList<string>> AckAsync(string projectId, string agent, IReadOnlyList<string> messageIds, DateTimeOffset at);
    Task<IReadOnlyList<Receipt>> GetReceiptsAsync(string projectId, string messageId);
    /// <summary>Messaggi del thread in ordine di id.</summary>
    Task<IReadOnlyList<Message>> ListThreadAsync(string projectId, string thread);
    /// <summary>Messaggi che rispondono a un dato messaggio, in ordine di id.</summary>
    Task<IReadOnlyList<Message>> ListRepliesAsync(string projectId, string messageId);
}

public sealed record TaskFilter(TaskState? Status = null, string? Assignee = null, string? Team = null);

public interface ITaskRepository
{
    Task<int> NextNumberAsync(string projectId);
    Task InsertAsync(BoardTask task);
    /// <summary>Aggiorna solo se la versione salvata è expectedVersion; restituisce false altrimenti.</summary>
    Task<bool> UpdateAsync(BoardTask task, int expectedVersion);
    Task<BoardTask?> GetAsync(string projectId, string taskId);
    Task<BoardTask?> GetByNumberAsync(string projectId, int number);
    Task<IReadOnlyList<BoardTask>> ListAsync(string projectId, TaskFilter filter);
    Task AddHistoryAsync(TaskHistoryEntry entry);
    Task<IReadOnlyList<TaskHistoryEntry>> ListHistoryAsync(string projectId, string taskId);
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

public interface IEventRepository
{
    Task InsertAsync(TeamEvent teamEvent);
    /// <summary>Eventi con id maggiore di afterId (tutti se null), in ordine di id.</summary>
    Task<IReadOnlyList<TeamEvent>> ListAsync(string projectId, string? afterId, int limit);
}
