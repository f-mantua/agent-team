using AgentTeam.Contracts;

namespace AgentTeam.Core.Domain;

// Immutable domain models (data-model.md). Every project entity carries ProjectId.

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
    /// <summary>Explicitly set status (idle or busy); waiting/offline are derived.</summary>
    AgentStatus ManualStatus,
    DateTimeOffset LastSeenAt,
    DateTimeOffset JoinedAt,
    DateTimeOffset? LeftAt)
{
    /// <summary>Full address: name@team, or "human" for the human.</summary>
    public string Address => Role == Roles.Human ? Name : $"{Name}@{Team}";
    public bool IsHuman => Role == Roles.Human;
}

/// <summary>Kind of an agent token (data-model.md AgentToken.kind).</summary>
/// <summary>The agent a token belongs to, with the token's kind and creation time.</summary>
public sealed record TokenMatch(Agent Agent, TokenKind Kind, DateTimeOffset CreatedAt, DateTimeOffset? ExpiresAt = null);

/// <summary>An authenticated caller: the agent and the kind of token it used.</summary>
public sealed record Caller(Agent Agent, TokenKind Kind);

public enum TokenKind
{
    /// <summary>From join: the agent's CLI or MCP session.</summary>
    Session,
    /// <summary>From board access: a revocable web board link, always for `human`.</summary>
    Board,
    /// <summary>From board access with an answer option (007): answers questions to the human, nothing else; always expires.</summary>
    Answer,
    Write,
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
    DateTimeOffset CreatedAt)
{
    /// <summary>Version the message was created with; stored messages keep theirs (protocol §9).</summary>
    public string ProtocolVersion { get; init; } = Protocol.Version;

    /// <summary>1.2, only on a question: nobody can answer it after this moment (`team permit` sets it).</summary>
    public bool NoWake { get; init; }
    public DateTimeOffset? ExpiresAt { get; init; }

    /// <summary>
    /// 2.2: names of the agents the human replaced, on the answer and on the notice to them; set by the server only, never empty.
    /// </summary>
    public IReadOnlyList<string>? InPlaceOf { get; init; }

    /// <summary>Tells an agent that the human answered in its place: it wakes nobody and is not unread once delivered.</summary>
    public bool IsNotice => Type == MessageType.Info && InPlaceOf is not null;
}

/// <summary>Delivery state of a message for one recipient (data-model.md Receipt).</summary>
public sealed record Receipt(
    string ProjectId,
    string MessageId,
    string Agent,
    DateTimeOffset? DeliveredAt,
    DateTimeOffset? AckedAt, bool NoWake = false);

/// <summary>010: one action an agent wants to run (specs/010-permission-delegation/data-model.md).</summary>
public sealed record Permission(
    string ProjectId,
    string Id,
    string Agent,
    string Team,
    string Tool,
    string Request,
    string? Category,
    string RouteReason,
    string? Task,
    PermissionState State,
    int LeadMinutes,
    int UndoSeconds,
    int HumanMinutes,
    /// <summary>The server run that created it: another run denies it, so no approval survives a restart.</summary>
    string ServerRun,
    DateTimeOffset CreatedAt)
{
    public DateTimeOffset? LeadUntil { get; init; }

    /// <summary>The question that asked the leads. Kept after they can no longer answer: it tells that message from an agent's own question (012).</summary>
    public string? LeadQuestionId { get; init; }
    public DateTimeOffset? UndoUntil { get; init; }
    public DateTimeOffset? HumanUntil { get; init; }
    public string? QuestionId { get; init; }
    public IReadOnlyList<PermissionAnswerDto> Answers { get; init; } = [];
    public string? Message { get; init; }
    public DateTimeOffset? ClosedAt { get; init; }

    public bool IsOpen() => ClosedAt is null;
}

public sealed record BoardTask(
    string Id,
    string ProjectId,
    int Number,
    string Title,
    string Description,
    TaskState Status,
    /// <summary>Status before moving to blocked, so it can be restored.</summary>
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

    /// <summary>The mark as stored: it may be outdated, TaskRelease says whether it counts.</summary>
    public DateTimeOffset? ReleasedAt { get; init; }
}

public sealed record TaskHistoryEntry(
    string ProjectId,
    string TaskId,
    DateTimeOffset At,
    string Actor,
    TaskState? FromStatus,
    TaskState ToStatus,
    string? Assignee,
    string? Reason)
{
    /// <summary>True for the creation entry and for every entry that moved the task to another status.</summary>
    public bool IsStatusChange => FromStatus is null || FromStatus != ToStatus;
}

/// <summary>An immutable remark on a task (specs/002-web-board/data-model.md TaskComment).</summary>
public sealed record TaskComment(
    string ProjectId,
    string Id,
    string TaskId,
    string Author,
    string Body,
    /// <summary>The `comment` message created with it; null when nobody had to be notified.</summary>
    string? MessageId,
    DateTimeOffset CreatedAt);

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
