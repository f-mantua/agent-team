namespace AgentTeam.Contracts;

/// <summary>Body of POST tasks/{id}/comments (specs/002-web-board/contracts/rest-api.md).</summary>
public sealed record AddCommentRequest
{
    public required string Body { get; init; }
}

/// <summary>An immutable remark on a task (specs/002-web-board/data-model.md TaskComment).</summary>
public sealed record TaskCommentDto
{
    public required string Id { get; init; }
    public required string TaskId { get; init; }
    /// <summary>e.g. "T-3".</summary>
    public required string TaskNumber { get; init; }
    public required string Author { get; init; }
    public required string Body { get; init; }
    /// <summary>The `comment` message created with it; null when nobody had to be notified.</summary>
    public string? MessageId { get; init; }
    /// <summary>Resolved recipients of that message (name@team).</summary>
    public IReadOnlyList<string> Recipients { get; init; } = [];
    public required DateTimeOffset CreatedAt { get; init; }
}
