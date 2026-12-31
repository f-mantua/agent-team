using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.TestSupport;

/// <summary>The pull requests of <see cref="InMemoryTeamStore"/>.</summary>
internal sealed class InMemoryPullRequests : IPullRequestRepository
{
    private Dictionary<(string ProjectId, string Id), PullRequest> Items { get; init; } = [];
    private List<TaskPullRequest> Links { get; init; } = [];
    private Dictionary<string, PullRequestCheckStatus> Checks { get; init; } = [];

    public InMemoryPullRequests Clone() => new() { Items = new(Items), Links = [.. Links], Checks = new(Checks) };

    public Task<PullRequest?> FindByUrlAsync(string projectId, string url) =>
        Task.FromResult(Items.Values.FirstOrDefault(p => p.ProjectId == projectId && p.Url == url));

    public Task SaveAsync(PullRequest pullRequest)
    {
        Items[(pullRequest.ProjectId, pullRequest.Id)] = pullRequest;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<PullRequest>> ListLinkedAsync(string projectId) =>
        Task.FromResult<IReadOnlyList<PullRequest>>([.. Links.Where(l => l.ProjectId == projectId)
            .Select(l => l.PullRequestId).Distinct().Order(StringComparer.Ordinal).Select(id => Items[(projectId, id)])]);

    public Task<bool> LinkAsync(TaskPullRequest link)
    {
        if (Links.Any(l => IsSame(l, link.ProjectId, link.TaskId, link.PullRequestId)))
        {
            return Task.FromResult(false);
        }
        Links.Add(link);
        return Task.FromResult(true);
    }

    public Task<bool> UnlinkAsync(string projectId, string taskId, string pullRequestId) =>
        Task.FromResult(Links.RemoveAll(l => IsSame(l, projectId, taskId, pullRequestId)) == 1);

    public Task<IReadOnlyList<TaskPullRequest>> ListLinksAsync(string projectId) =>
        Task.FromResult<IReadOnlyList<TaskPullRequest>>([.. Links.Where(l => l.ProjectId == projectId)]);

    public Task<PullRequestCheckStatus> GetCheckAsync(string projectId) =>
        Task.FromResult(Checks.GetValueOrDefault(projectId) ?? new PullRequestCheckStatus(projectId));

    public Task SaveCheckAsync(PullRequestCheckStatus status)
    {
        Checks[status.ProjectId] = status;
        return Task.CompletedTask;
    }

    private static bool IsSame(TaskPullRequest link, string projectId, string taskId, string pullRequestId) =>
        link.ProjectId == projectId && link.TaskId == taskId && link.PullRequestId == pullRequestId;
}
