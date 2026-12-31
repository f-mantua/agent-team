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

/// <summary>A board task. Not sealed: <see cref="BoardTaskDto"/> extends it for the web board.</summary>
public record TaskDto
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
    /// <summary>Time of the last status change (task creation if none); data-model.md Task.statusChangedAt.</summary>
    public DateTimeOffset StatusChangedAt { get; init; }
    /// <summary>Reason of the transition into blocked, only while blocked; data-model.md Task.blockedReason.</summary>
    public string? BlockedReason { get; init; }
    /// <summary>2.1: when the finished work was released; only on a task in done (data-model.md Task.releasedAt).</summary>
    public DateTimeOffset? ReleasedAt { get; init; }
    /// <summary>2.1: the linked pull requests; absent without links (data-model.md Task.pullRequests).</summary>
    public IReadOnlyList<PullRequestDto>? PullRequests { get; init; }
    /// <summary>2.1: what the task waits for, because of its pull requests (data-model.md Task.mergeStatus).</summary>
    public MergeStatus? MergeStatus { get; init; }
    public IReadOnlyList<TaskHistoryEntryDto>? History { get; init; }
}

public sealed record ClaimTaskRequest(int? ExpectedVersion = null);

public sealed record AssignTaskRequest(string Assignee, int? ExpectedVersion = null);

/// <summary>2.1: marks tasks in done as Released: 1 to 50 tasks, all or nothing.</summary>
public sealed record ReleaseTasksRequest
{
    public required IReadOnlyList<string> Tasks { get; init; }
}

public sealed record UpdateTaskStatusRequest
{
    public required TaskState Status { get; init; }
    public string? Reason { get; init; }
    public int? ExpectedVersion { get; init; }
}
