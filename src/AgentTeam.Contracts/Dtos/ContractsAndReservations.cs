namespace AgentTeam.Contracts;

public sealed record PublishContractRequest
{
    public required string Content { get; init; }
    public string? Summary { get; init; }
    public string? Description { get; init; }
}

public sealed record ContractDto
{
    public required string Name { get; init; }
    public required string Owner { get; init; }
    public string? Description { get; init; }
    public required int LatestVersion { get; init; }
    public IReadOnlyList<string> Subscribers { get; init; } = [];
    public required DateTimeOffset CreatedAt { get; init; }
}

public sealed record ContractVersionDto
{
    public required string Name { get; init; }
    public required int Version { get; init; }
    public required string Content { get; init; }
    public string? Summary { get; init; }
    public required string PublishedBy { get; init; }
    public required DateTimeOffset PublishedAt { get; init; }
}

public sealed record ReserveFilesRequest
{
    public required IReadOnlyList<string> Patterns { get; init; }
    public string? Reason { get; init; }
    public int? TtlMinutes { get; init; }
}

public sealed record ReservationDto
{
    public required string Id { get; init; }
    public required string Agent { get; init; }
    public required IReadOnlyList<string> Patterns { get; init; }
    public string? Reason { get; init; }
    public required DateTimeOffset ExpiresAt { get; init; }
    public DateTimeOffset? ReleasedAt { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required bool Active { get; init; }
}

/// <summary>Elemento di details.conflicts per reservation_conflict.</summary>
public sealed record ReservationConflictDto(string Agent, IReadOnlyList<string> Patterns, DateTimeOffset ExpiresAt);
