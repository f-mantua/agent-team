using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>
/// Pull requests on tasks (specs/011-task-pull-requests): who links them, and the list of what waits for a merge.
/// Linking and removing are in the task's history; they change neither its state nor its version, and send no message.
/// </summary>
public sealed class PullRequestService(ITeamStore store, TimeProvider time, IIdGenerator ids, EventService events)
{
    public const int MaxTasksPerRequest = 50;
    public const int MaxPerTask = 20;

    /// <summary>Links the pull request to every task, or to none. A link that is already there stays as it is.</summary>
    public async Task<LinkedPullRequestDto> LinkAsync(Agent caller, PullRequestLinkRequest request, CancellationToken ct = default)
    {
        var address = Check(request);
        return await ChangeAsync(caller, request.Tasks, "linked PR", async s =>
        {
            var known = await s.PullRequests.FindByUrlAsync(caller.ProjectId, address.Url);
            var pullRequest = known ?? new PullRequest(caller.ProjectId, ids.NewId(), address.Url, address.Repository, address.Number);
            if (known is null)
            {
                await s.PullRequests.SaveAsync(pullRequest);
            }
            return pullRequest;
        }, async (s, task, pullRequest) =>
        {
            if (!await s.PullRequests.LinkAsync(new TaskPullRequest(caller.ProjectId, task.Id, pullRequest.Id, caller.Name, time.GetUtcNow())))
            {
                return false;
            }
            // Thrown inside the write: the links made so far are undone.
            return (await s.PullRequests.ListLinksAsync(caller.ProjectId)).Count(l => l.TaskId == task.Id) <= MaxPerTask ? true
                : throw TeamException.Conflict(ErrorCodes.TooManyPullRequests,
                    $"{task.DisplayNumber} already has {MaxPerTask} pull requests, the most a task can have.", ("task", task.DisplayNumber));
        }, ct);
    }

    /// <summary>Removes the pull request from every task. A task that does not have it stays as it is.</summary>
    public async Task<LinkedPullRequestDto> UnlinkAsync(Agent caller, PullRequestLinkRequest request, CancellationToken ct = default)
    {
        var address = Check(request);
        return await ChangeAsync(caller, request.Tasks, "removed PR",
            async s => await s.PullRequests.FindByUrlAsync(caller.ProjectId, address.Url)
                ?? throw TeamException.Validation("This pull request was never linked to a task of this project.", ("field", "url")),
            (s, task, pullRequest) => s.PullRequests.UnlinkAsync(caller.ProjectId, task.Id, pullRequest.Id), ct);
    }

    /// <summary>Every linked pull request once, oldest first, with its tasks, and how recent the states are.</summary>
    public Task<PullRequestListDto> ListAsync(Agent caller, CancellationToken ct = default) =>
        store.ReadAsync(async s =>
        {
            var linked = await ProjectPullRequests.LoadAsync(s, caller.ProjectId);
            var check = await s.PullRequests.GetCheckAsync(caller.ProjectId);
            return new PullRequestListDto
            {
                PullRequests = await WithTasksAsync(s, caller.ProjectId, linked, linked.All),
                Check = new PullRequestCheckDto
                {
                    Periodic = check.Periodic,
                    UpToDate = MergeRule.IsUpToDate(linked.All, check, time.GetUtcNow()),
                    LastSuccessAt = check.LastSuccessAt,
                    LastProblem = check.LastProblem,
                },
            };
        }, ct);

    private static PullRequestAddress Check(PullRequestLinkRequest request)
    {
        if (request.Tasks is not { Count: >= 1 and <= MaxTasksPerRequest })
        {
            throw TeamException.Validation($"Name 1 to {MaxTasksPerRequest} tasks.", ("field", "tasks"));
        }
        return PullRequestAddress.Parse(request.Url);
    }

    /// <summary>
    /// One write: finds the pull request, applies the change to each task and records the ones that changed. Any error
    /// leaves everything as it was.
    /// </summary>
    private async Task<LinkedPullRequestDto> ChangeAsync(Agent caller, IReadOnlyList<string> tasks, string what,
        Func<IStoreSession, Task<PullRequest>> find, Func<IStoreSession, BoardTask, PullRequest, Task<bool>> change, CancellationToken ct)
    {
        var (dto, recorded) = await store.WriteAsync(async s =>
        {
            var pullRequest = await find(s);
            var changed = new List<TeamEvent>();
            foreach (var number in tasks.Select(t => t ?? ""))
            {
                var task = await s.FindTaskAsync(caller.ProjectId, number) ?? throw TaskService.NotFound(number);
                if (await change(s, task, pullRequest))
                {
                    await s.Tasks.AddHistoryAsync(new TaskHistoryEntry(caller.ProjectId, task.Id, time.GetUtcNow(), caller.Name,
                        task.Status, task.Status, task.Assignee, $"{what} {pullRequest.Url}"));
                    changed.Add(await events.RecordTaskAsync(s, caller.Name, EventKinds.TaskUpdated, task));
                }
            }
            var linked = await ProjectPullRequests.LoadAsync(s, caller.ProjectId);
            return ((await WithTasksAsync(s, caller.ProjectId, linked, [pullRequest]))[0], changed);
        }, ct);
        events.Publish(recorded);
        return dto;
    }

    private static async Task<IReadOnlyList<LinkedPullRequestDto>> WithTasksAsync(IStoreSession s, string projectId,
        ProjectPullRequests linked, IReadOnlyList<PullRequest> pullRequests)
    {
        var changes = await s.Tasks.ListLastStatusChangesAsync(projectId);
        var tasks = (await s.Tasks.ListAsync(projectId, new TaskFilter()))
            .Select(t => linked.AddTo(TaskService.ToDto(t, changes.GetValueOrDefault(t.Id)))).ToList();
        return [.. pullRequests.Select(p => new LinkedPullRequestDto(ProjectPullRequests.ToDto(p))
        {
            Tasks = [.. tasks.Where(t => t.PullRequests?.Any(x => x.Id == p.Id) == true).Select(ToLinkedTask)],
        })];
    }

    private static PullRequestTaskDto ToLinkedTask(TaskDto t) => new()
    {
        Number = t.Number,
        Title = t.Title,
        Status = t.Status,
        ReleasedAt = t.ReleasedAt,
        MergeStatus = t.MergeStatus,
    };
}
