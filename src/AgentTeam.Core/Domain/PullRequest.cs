using AgentTeam.Contracts;

namespace AgentTeam.Core.Domain;

// Pull requests on tasks (specs/011-task-pull-requests/data-model.md).

/// <summary>A pull request, once per project and address.</summary>
public sealed record PullRequest(string ProjectId, string Id, string Url, string? Repository, int? Number)
{
    public PullRequestState State { get; init; } = PullRequestState.Unchecked;
    public PullRequestProblem? Problem { get; init; }
    /// <summary>Only when merged, like <see cref="MergedAt"/>.</summary>
    public string? MergeCommit { get; init; }
    public DateTimeOffset? MergedAt { get; init; }
    /// <summary>Last successful reading, server time.</summary>
    public DateTimeOffset? CheckedAt { get; init; }
}

/// <summary>A pull request linked to a task.</summary>
public sealed record TaskPullRequest(string ProjectId, string TaskId, string PullRequestId, string LinkedBy, DateTimeOffset LinkedAt);

/// <summary>The project's checks of its pull requests.</summary>
public sealed record PullRequestCheckStatus(string ProjectId)
{
    /// <summary>The human's switch for the periodic check.</summary>
    public bool Periodic { get; init; }
    /// <summary>Last check that reached GitHub.</summary>
    public DateTimeOffset? LastSuccessAt { get; init; }
    public DateTimeOffset? LastAttemptAt { get; init; }
    public string? LastBy { get; init; }
    public PullRequestCheckProblem? LastProblem { get; init; }
}
