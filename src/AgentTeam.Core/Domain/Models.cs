using AgentTeam.Contracts;

namespace AgentTeam.Core.Domain;

// Modelli di dominio immutabili (data-model.md). Ogni entità di progetto porta ProjectId.

public sealed record Project(
    string Id,
    string Name,
    string? RootPath,
    BoardProvider BoardProvider,
    IReadOnlyDictionary<string, string> BoardSettings,
    DateTimeOffset CreatedAt);

public sealed record Team(string ProjectId, string Name, string? Lead, DateTimeOffset CreatedAt);

public sealed record Agent(
    string ProjectId,
    string Name,
    string Team,
    string Role,
    CliKind CliKind,
    string TokenHash,
    /// <summary>Stato impostato esplicitamente (idle o busy); waiting/offline sono derivati.</summary>
    AgentStatus ManualStatus,
    DateTimeOffset LastSeenAt,
    DateTimeOffset JoinedAt,
    DateTimeOffset? LeftAt)
{
    /// <summary>Indirizzo completo: nome@team, oppure "human" per l'umano.</summary>
    public string Address => Role == Roles.Human ? Name : $"{Name}@{Team}";
    public bool IsHuman => Role == Roles.Human;
}

public sealed record MessageRef(RefKind Kind, string Value, bool? Pushed, string? Note);

public sealed record Message(
    string Id,
    string ProjectId,
    string From,
    IReadOnlyList<string> ToRaw,
    IReadOnlyList<string> Recipients,
    MessageType Type,
    string Thread,
    string? ReplyTo,
    Priority Priority,
    string Body,
    IReadOnlyList<MessageRef> Refs,
    string? IdempotencyKey,
    DateTimeOffset CreatedAt);

/// <summary>Stato di consegna di un messaggio per un destinatario (data-model.md Receipt).</summary>
public sealed record Receipt(
    string ProjectId,
    string MessageId,
    string Agent,
    DateTimeOffset? DeliveredAt,
    DateTimeOffset? AckedAt);

public sealed record BoardTask(
    string Id,
    string ProjectId,
    int Number,
    string Title,
    string Description,
    TaskState Status,
    /// <summary>Stato prima del passaggio a blocked, per ripristinarlo.</summary>
    TaskState? StatusBeforeBlocked,
    string? Assignee,
    string? Team,
    string CreatedBy,
    IReadOnlyList<string> DependsOn,
    IReadOnlyList<MessageRef> Refs,
    string? ExternalId,
    string? ExternalUrl,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public string DisplayNumber => $"T-{Number}";
}

public sealed record TaskHistoryEntry(
    string ProjectId,
    string TaskId,
    DateTimeOffset At,
    string Actor,
    TaskState? FromStatus,
    TaskState ToStatus,
    string? Assignee,
    string? Reason);

public sealed record Contract(
    string ProjectId,
    string Name,
    string Owner,
    string? Description,
    int LatestVersion,
    DateTimeOffset CreatedAt);

public sealed record ContractVersion(
    string ProjectId,
    string Name,
    int Version,
    string Content,
    string? Summary,
    string PublishedBy,
    DateTimeOffset PublishedAt);

public sealed record FileReservation(
    string Id,
    string ProjectId,
    string Agent,
    IReadOnlyList<string> Patterns,
    string? Reason,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? ReleasedAt,
    DateTimeOffset CreatedAt)
{
    public bool IsActive(DateTimeOffset now) => ReleasedAt is null && ExpiresAt > now;
}

public sealed record TeamEvent(
    string Id,
    string ProjectId,
    DateTimeOffset At,
    string Actor,
    string Kind,
    string? SubjectId,
    string? DataJson);
