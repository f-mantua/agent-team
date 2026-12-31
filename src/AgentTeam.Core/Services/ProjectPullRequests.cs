using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>The linked pull requests of a project, from one store read.</summary>
internal sealed class ProjectPullRequests
{
    private readonly ILookup<string, PullRequest> _byTask;

    private ProjectPullRequests(IReadOnlyList<PullRequest> all, IReadOnlyList<TaskPullRequest> links)
    {
        All = all;
        Links = links;
        var byId = all.ToDictionary(p => p.Id, StringComparer.Ordinal);
        _byTask = links.ToLookup(l => l.TaskId, l => byId[l.PullRequestId], StringComparer.Ordinal);
    }

    /// <summary>Each linked pull request once.</summary>
    public IReadOnlyList<PullRequest> All { get; }
    public IReadOnlyList<TaskPullRequest> Links { get; }

    public static async Task<ProjectPullRequests> LoadAsync(IStoreSession s, string projectId) =>
        new(await s.PullRequests.ListLinkedAsync(projectId), await s.PullRequests.ListLinksAsync(projectId));

    public IReadOnlyList<PullRequest> Of(string taskId) => [.. _byTask[taskId]];

    /// <summary>The task with its pull requests and what it waits for; unchanged when it has none.</summary>
    public TaskDto AddTo(TaskDto task)
    {
        var mine = Of(task.Id);
        return mine.Count == 0 ? task : task with
        {
            PullRequests = [.. mine.Select(ToDto)],
            MergeStatus = MergeRule.StatusOf(task.Status, task.ReleasedAt is not null, mine),
        };
    }

    public static PullRequestDto ToDto(PullRequest p) => new()
    {
        Id = p.Id,
        Url = p.Url,
        Repository = p.Repository,
        Number = p.Number,
        State = p.State,
        Problem = p.Problem,
        MergeCommit = p.MergeCommit,
        MergedAt = p.MergedAt,
        CheckedAt = p.CheckedAt,
    };
}
