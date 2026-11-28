using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Abstractions;

/// <summary>Risveglia chi attende messaggi (research.md R4). In-process, nessun polling sul DB.</summary>
public interface IInboxNotifier
{
    /// <summary>Task che si completa alla prossima consegna per l'agente (o alla cancellazione).</summary>
    Task WaitForSignalAsync(string projectId, string agent, CancellationToken ct);
    void Signal(string projectId, string agent);
    /// <summary>Numero di attese aperte per l'agente (per lo stato "waiting").</summary>
    int ActiveWaiters(string projectId, string agent);
}

/// <summary>Riceve gli eventi appena registrati (per la vista in tempo reale).</summary>
public interface IEventSink
{
    void Publish(TeamEvent teamEvent);
}

/// <summary>Genera e verifica token di sessione degli agenti (research.md R8).</summary>
public interface ITokenService
{
    string NewToken();
    string Hash(string token);
}

/// <summary>
/// Board dei task di un progetto: dove vivono i task (provider: local in v1, github in v2).
/// Le regole (transizioni, notifiche) stanno in TaskService; la board si occupa della persistenza.
/// </summary>
public interface ITaskBoard
{
    Contracts.BoardProvider Provider { get; }
    Task<BoardTask> CreateAsync(BoardTask draft, TaskHistoryEntry created, CancellationToken ct);
    Task<BoardTask?> GetAsync(string projectId, string idOrNumber, CancellationToken ct);
    Task<IReadOnlyList<BoardTask>> ListAsync(string projectId, TaskFilter filter, CancellationToken ct);
    Task<IReadOnlyList<TaskHistoryEntry>> HistoryAsync(string projectId, string taskId, CancellationToken ct);
    /// <summary>Salva la nuova versione se quella attuale è expectedVersion; altrimenti restituisce false.</summary>
    Task<bool> UpdateAsync(BoardTask next, int expectedVersion, TaskHistoryEntry entry, CancellationToken ct);
}
