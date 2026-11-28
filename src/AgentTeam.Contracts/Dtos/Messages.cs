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
    public required IReadOnlyList<string> To { get; init; }
    public required MessageType Type { get; init; }
    public required string Body { get; init; }
    public string? Thread { get; init; }
    public string? ReplyTo { get; init; }
    public Priority? Priority { get; init; }
    public IReadOnlyList<RefDto>? Refs { get; init; }
    public string? IdempotencyKey { get; init; }
}

public sealed record ReceiptDto
{
    /// <summary>Destinatario (valorizzato nella lista receipts vista dal mittente).</summary>
    public string? Agent { get; init; }
    public DateTimeOffset? DeliveredAt { get; init; }
    public DateTimeOffset? AckedAt { get; init; }
}

/// <summary>Busta del messaggio v1.0 (docs/protocol/message.schema.json).</summary>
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
    /// <summary>Stato per il lettore (solo nelle letture di inbox).</summary>
    public ReceiptDto? Receipt { get; init; }
    /// <summary>Stato per destinatario (solo per il mittente).</summary>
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

public sealed record AskResponse(MessageDto Question, MessageDto? Answer);
