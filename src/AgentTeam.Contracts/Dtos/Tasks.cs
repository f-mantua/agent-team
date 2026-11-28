namespace AgentTeam.Contracts;

public sealed record CreateTaskRequest
{
    public required string Title { get; init; }
    public string? Description { get; init; }
    public string? Assignee { get; init; }
    public string? Team { get; init; }
    public IReadOnlyList<string>? DependsOn { get; init; }
    public IReadOnlyList<RefDto>? Refs { get; init; }
    public string? ExternalId { get; init; }
    public string? ExternalUrl { get; init; }
}

public sealed record TaskHistoryEntryDto
{
    public required DateTimeOffset At { get; init; }
    public required string Actor { get; init; }
    public TaskState? FromStatus { get; init; }
    public required TaskState ToStatus { get; init; }
    public string? Assignee { get; init; }
    public string? Reason { get; init; }
}

public sealed record TaskDto
{
    public required string Id { get; init; }
    /// <summary>Human-readable number, e.g. "T-12".</summary>
    public required string Number { get; init; }
    public required string Title { get; init; }
    public string Description { get; init; } = "";
    public required TaskState Status { get; init; }
    public string? Assignee { get; init; }
    public string? Team { get; init; }
    public required string CreatedBy { get; init; }
    public IReadOnlyList<string> DependsOn { get; init; } = [];
    public IReadOnlyList<RefDto> Refs { get; init; } = [];
    public string? ExternalId { get; init; }
    public string? ExternalUrl { get; init; }
    public required int Version { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required DateTimeOffset UpdatedAt { get; init; }
    public IReadOnlyList<TaskHistoryEntryDto>? History { get; init; }
}

public sealed record ClaimTaskRequest(int? ExpectedVersion = null);

public sealed record AssignTaskRequest(string Assignee);

public sealed record UpdateTaskStatusRequest
{
    public required TaskState Status { get; init; }
    public string? Reason { get; init; }
    public int? ExpectedVersion { get; init; }
}
