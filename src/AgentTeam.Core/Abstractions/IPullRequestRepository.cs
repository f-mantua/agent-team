using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Abstractions;

/// <summary>Pull requests, their links to tasks and the project's check status (specs/011-task-pull-requests).</summary>
public interface IPullRequestRepository
{
    Task<PullRequest?> FindByUrlAsync(string projectId, string url);
    /// <summary>Adds the pull request, or replaces the one with the same id.</summary>
    Task SaveAsync(PullRequest pullRequest);
    /// <summary>The pull requests linked to at least one task, oldest first.</summary>
    Task<IReadOnlyList<PullRequest>> ListLinkedAsync(string projectId);
    /// <summary>False when the link is already there: it keeps its author and time.</summary>
    Task<bool> LinkAsync(TaskPullRequest link);
    /// <summary>False when there was no such link. The pull request is kept.</summary>
    Task<bool> UnlinkAsync(string projectId, string taskId, string pullRequestId);
    /// <summary>All the links of the project, in the order they were made.</summary>
    Task<IReadOnlyList<TaskPullRequest>> ListLinksAsync(string projectId);
    /// <summary>The project's check status; the default one if no check was made and the switch was never used.</summary>
    Task<PullRequestCheckStatus> GetCheckAsync(string projectId);
    Task SaveCheckAsync(PullRequestCheckStatus status);
}
