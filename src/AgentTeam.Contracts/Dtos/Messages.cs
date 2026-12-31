namespace AgentTeam.Contracts;

public sealed record RefDto
{
    public required RefKind Kind { get; init; }
    public required string Value { get; init; }
    public bool? Pushed { get; init; }
    public string? Note { get; init; }
}

public sealed record SendMessageRequest
{
    public bool? NoWake { get; init; }
    public required IReadOnlyList<string> To { get; init; }
    public required MessageType Type { get; init; }
    public required string Body { get; init; }
    public string? Thread { get; init; }
    public string? ReplyTo { get; init; }
    public Priority? Priority { get; init; }
    public IReadOnlyList<RefDto>? Refs { get; init; }
    public string? IdempotencyKey { get; init; }

    /// <summary>1.2, only on a question: after this moment nobody can answer it any more (`team permit` sets it).</summary>
    public DateTimeOffset? ExpiresAt { get; init; }
}

public sealed record ReceiptDto
{
    /// <summary>Recipient (set in the receipts list seen by the sender).</summary>
    public string? Agent { get; init; }
    public DateTimeOffset? DeliveredAt { get; init; }
    public DateTimeOffset? AckedAt { get; init; }
}

/// <summary>Message envelope v2.2 (docs/protocol/message.schema.json).</summary>
public sealed record MessageDto
{
    public required string Id { get; init; }
    public string ProtocolVersion { get; init; } = Protocol.Version;
    public required string ProjectId { get; init; }
    public required string From { get; init; }
    public required IReadOnlyList<string> To { get; init; }
    public IReadOnlyList<string> Recipients { get; init; } = [];
    public required MessageType Type { get; init; }
    public required string Thread { get; init; }
    public string? ReplyTo { get; init; }
    public Priority Priority { get; init; } = Priority.Normal;
    public required string Body { get; init; }
    public IReadOnlyList<RefDto> Refs { get; init; } = [];
    public string? IdempotencyKey { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    /// <summary>1.2: only on a question; it cannot be answered after this moment.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }
    /// <summary>2.2: the agents the human replaced with this answer; only the server sets it.</summary>
    public IReadOnlyList<string>? InPlaceOf { get; init; }
    /// <summary>State for the reader (inbox reads only).</summary>
    public ReceiptDto? Receipt { get; init; }
    /// <summary>Per-recipient state (sender only).</summary>
    public IReadOnlyList<ReceiptDto>? Receipts { get; init; }
}

public sealed record AckRequest(IReadOnlyList<string> Ids);

public sealed record AskRequest
{
    public required string To { get; init; }
    public required string Body { get; init; }
    public string? Thread { get; init; }
    public int TimeoutSeconds { get; init; } = 60;
}

/// <summary>Body of POST questions/{questionId}/answer.</summary>
public sealed record AnswerRequest
{
    public required string Body { get; init; }
}

public sealed record AskResponse(MessageDto Question, MessageDto? Answer);
