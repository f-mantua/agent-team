using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>What pull requests mean for their tasks (specs/011-task-pull-requests/data-model.md).</summary>
internal static class MergeRule
{
    /// <summary>How long after a successful check the states count as recent.</summary>
    private static readonly TimeSpan Recent = TimeSpan.FromMinutes(15);

    /// <summary>What the task waits for, or null (data-model.md Task.mergeStatus: the first that applies).</summary>
    public static MergeStatus? StatusOf(TaskState status, bool released, IReadOnlyList<PullRequest> pullRequests)
    {
        if (released || pullRequests.Count == 0)
        {
            return null;
        }
        if (pullRequests.Any(p => p.State == PullRequestState.Closed || p.Problem is not null))
        {
            return MergeStatus.NeedsHuman;
        }
        if (AllMerged(pullRequests))
        {
            return MergeStatus.MergedNotReleased;
        }
        return status == TaskState.Done && pullRequests.All(p => p.State != PullRequestState.Draft) ? MergeStatus.WaitingForMerge : null;
    }

    /// <summary>Whether a merge recorded now releases the task: it is finished, and nothing else is left to merge.</summary>
    public static bool Releases(TaskState status, bool released, IReadOnlyList<PullRequest> pullRequests) =>
        status is TaskState.Review or TaskState.Done && !released && AllMerged(pullRequests);

    /// <summary>The pull request after a reading. One that was not found keeps its last known state.</summary>
    public static PullRequest Apply(PullRequest before, PullRequestResultDto read, DateTimeOffset now) => read.State switch
    {
        PullRequestReading.NotFound => before with { Problem = PullRequestProblem.NotFound },
        PullRequestReading.Merged => before with
        {
            State = PullRequestState.Merged,
            Problem = null,
            MergeCommit = read.MergeCommit!.ToLowerInvariant(),
            MergedAt = read.MergedAt,
            CheckedAt = now,
        },
        _ => before with
        {
            State = read.State switch
            {
                PullRequestReading.Draft => PullRequestState.Draft,
                PullRequestReading.Closed => PullRequestState.Closed,
                _ => PullRequestState.Open,
            },
            Problem = null,
            CheckedAt = now,
        },
    };

    private static bool AllMerged(IReadOnlyList<PullRequest> pullRequests) => pullRequests.All(p => p.State == PullRequestState.Merged);

    /// <summary>False when a PR that a check can read may have changed since the last successful one.</summary>
    public static bool IsUpToDate(IEnumerable<PullRequest> linked, PullRequestCheckStatus check, DateTimeOffset now) =>
        now - check.LastSuccessAt <= Recent || !linked.Any(CanChange);

    private static bool CanChange(PullRequest p) =>
        p.Repository is not null && p.State is PullRequestState.Unchecked or PullRequestState.Open or PullRequestState.Draft;
}
