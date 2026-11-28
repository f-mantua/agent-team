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

/// <summary>Board dei task di un progetto (provider: local in v1, github in v2).</summary>
public interface ITaskBoard
{
    Contracts.BoardProvider Provider { get; }
}
