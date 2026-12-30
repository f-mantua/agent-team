using System.Diagnostics.CodeAnalysis;

namespace AgentTeam.Contracts;

// 2.1: pull requests on tasks (specs/011-task-pull-requests/contracts/pull-requests.md).

/// <summary>What the last check read about a PR; unchecked until the first one.</summary>
public enum PullRequestState { Unchecked, Open, Draft, Merged, Closed }

/// <summary>Why a PR could not be read: it does not exist, or this GitHub user has no access.</summary>
public enum PullRequestProblem { NotFound }

/// <summary>Why a check stopped before reading the PRs.</summary>
public enum PullRequestCheckProblem { Unreachable, SignedOut, GhMissing, Unexpected }

/// <summary>What a task with pull requests waits for (data-model.md Task.mergeStatus).</summary>
public enum MergeStatus { NeedsHuman, MergedNotReleased, WaitingForMerge }

/// <summary>A pull request. Not sealed: <see cref="LinkedPullRequestDto"/> adds its tasks.</summary>
public record PullRequestDto
{
    public required string Id { get; init; }
    public required string Url { get; init; }
    /// <summary>owner/repo, for github.com only.</summary>
    public string? Repository { get; init; }
    public int? Number { get; init; }
    public required PullRequestState State { get; init; }
    public PullRequestProblem? Problem { get; init; }
    public string? MergeCommit { get; init; }
    public DateTimeOffset? MergedAt { get; init; }
    public DateTimeOffset? CheckedAt { get; init; }
}

/// <summary>A pull request with the tasks it is linked to.</summary>
public sealed record LinkedPullRequestDto : PullRequestDto
{
    public LinkedPullRequestDto()
    {
    }

    /// <summary>Copies every field of <paramref name="pullRequest"/>.</summary>
    [SetsRequiredMembers]
    public LinkedPullRequestDto(PullRequestDto pullRequest) : base(pullRequest)
    {
    }

    public IReadOnlyList<PullRequestTaskDto> Tasks { get; init; } = [];
}

public sealed record PullRequestTaskDto
{
    /// <summary>Human-readable number, e.g. "T-12".</summary>
    public required string Number { get; init; }
    public required string Title { get; init; }
    public required TaskState Status { get; init; }
    public DateTimeOffset? ReleasedAt { get; init; }
    public MergeStatus? MergeStatus { get; init; }
}

/// <summary>How recent the states are.</summary>
public sealed record PullRequestCheckDto
{
    public required bool Periodic { get; init; }
    public required bool UpToDate { get; init; }
    public DateTimeOffset? LastSuccessAt { get; init; }
    public PullRequestCheckProblem? LastProblem { get; init; }
}

public sealed record PullRequestListDto
{
    public IReadOnlyList<LinkedPullRequestDto> PullRequests { get; init; } = [];
    public required PullRequestCheckDto Check { get; init; }
}

/// <summary>Links a PR to tasks, or removes it from them: 1 to 50 tasks, all or nothing.</summary>
public sealed record PullRequestLinkRequest
{
    public required string Url { get; init; }
    public required IReadOnlyList<string> Tasks { get; init; }
}
