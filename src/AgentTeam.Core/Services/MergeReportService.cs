using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>
/// Records what a check read about the linked pull requests, and releases the finished tasks whose pull requests are now
/// all merged (specs/011-task-pull-requests/data-model.md "Recording a report"). Everything is one write, and only a pull
/// request that becomes merged now releases tasks: repeated or simultaneous reports change nothing more.
/// </summary>
public sealed class MergeReportService(ITeamStore store, TimeProvider time, EventService events)
{
    public const int MaxResults = 1000;

    public async Task<PullRequestReportDto> RecordAsync(Agent caller, PullRequestReportRequest report, CancellationToken ct = default)
    {
        Check(report);
        var (changed, recorded) = await store.WriteAsync(async s =>
        {
            var now = time.GetUtcNow();
            var log = new List<TeamEvent>();
            await SaveCheckAsync(s, caller, report.Problem, now, log);
            var updated = await SaveReadingsAsync(s, caller, report.Results ?? [], now, log);
            var merged = updated.Where(p => p.State == PullRequestState.Merged).Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
            var released = merged.Count == 0 ? [] : await ReleaseAsync(s, caller, merged, now, log);
            return (new PullRequestReportDto { PullRequests = [.. updated.Select(ProjectPullRequests.ToDto)], Released = released }, log);
        }, ct);
        events.Publish(recorded);
        return changed;
    }

    private static void Check(PullRequestReportRequest report)
    {
        var given = report.Results is { Count: >= 1 and <= MaxResults } results && results.All(r => r is not null);
        if (report.Problem is null ? !given : report.Results is not null)
        {
            throw TeamException.Validation($"Report 1 to {MaxResults} results, or the problem that stopped the check.", ("field", "results"));
        }
        // JSON lets any number through.
        if (report.Problem is { } problem && !Enum.IsDefined(problem))
        {
            throw TeamException.Validation("Unknown problem.", ("field", "problem"));
        }
        if ((report.Results ?? []).Any(r => !Enum.IsDefined(r.State)))
        {
            throw TeamException.Validation("Unknown state of a pull request.", ("field", "state"));
        }
        foreach (var r in (report.Results ?? []).Where(r => r.State == PullRequestReading.Merged))
        {
            if (!PullRequestResultDto.IsCommit(r.MergeCommit))
            {
                throw TeamException.Validation("A merge needs its commit: 40 or 64 hexadecimal characters.", ("field", "mergeCommit"));
            }
            if (r.MergedAt is null)
            {
                throw TeamException.Validation("A merge needs its time.", ("field", "mergedAt"));
            }
        }
    }

    private async Task SaveCheckAsync(IStoreSession s, Agent caller, PullRequestCheckProblem? problem, DateTimeOffset now, List<TeamEvent> log)
    {
        var before = await s.PullRequests.GetCheckAsync(caller.ProjectId);
        await s.PullRequests.SaveCheckAsync(before with
        {
            LastAttemptAt = now,
            LastBy = caller.Name,
            LastProblem = problem,
            LastSuccessAt = problem is null ? now : before.LastSuccessAt,
        });
        if (before.LastProblem != problem)
        {
            log.Add(await events.RecordAsync(s, caller.ProjectId, caller.Name, EventKinds.PullRequestCheck, null, new { lastProblem = problem }));
        }
    }

    /// <summary>Stores the results about linked GitHub pull requests that are not merged yet, and returns those that changed.</summary>
    private async Task<IReadOnlyList<PullRequest>> SaveReadingsAsync(IStoreSession s, Agent caller,
        IReadOnlyList<PullRequestResultDto> results, DateTimeOffset now, List<TeamEvent> log)
    {
        var known = (await s.PullRequests.ListLinkedAsync(caller.ProjectId))
            .Where(p => p.Repository is not null).ToDictionary(p => p.Id, StringComparer.Ordinal);
        var changed = new List<PullRequest>();
        // The last result counts if a pull request is there twice.
        foreach (var r in results.GroupBy(r => r.Id ?? "", StringComparer.Ordinal).Select(g => g.Last()))
        {
            if (!known.TryGetValue(r.Id ?? "", out var before) || before.State == PullRequestState.Merged)
            {
                continue;
            }
            var after = MergeRule.Apply(before, r, now);
            await s.PullRequests.SaveAsync(after);
            if ((after.State, after.Problem) != (before.State, before.Problem))
            {
                changed.Add(after);
                log.Add(await events.RecordAsync(s, caller.ProjectId, caller.Name, EventKinds.PullRequestUpdated, after.Id, ProjectPullRequests.ToDto(after)));
            }
        }
        return changed;
    }

    /// <summary>Releases the tasks of the pull requests merged now, as they are inside this write.</summary>
    private async Task<IReadOnlyList<PullRequestTaskDto>> ReleaseAsync(IStoreSession s, Agent caller, HashSet<string> merged,
        DateTimeOffset now, List<TeamEvent> log)
    {
        var linked = await ProjectPullRequests.LoadAsync(s, caller.ProjectId);
        var changes = await s.Tasks.ListLastStatusChangesAsync(caller.ProjectId);
        var released = new List<PullRequestTaskDto>();
        foreach (var taskId in linked.Links.Where(l => merged.Contains(l.PullRequestId)).Select(l => l.TaskId).Distinct(StringComparer.Ordinal))
        {
            var task = (await s.Tasks.GetAsync(caller.ProjectId, taskId))!;
            var lastStatusChange = changes.GetValueOrDefault(taskId);
            var pullRequests = linked.Of(taskId);
            if (!MergeRule.Releases(task.Status, TaskRelease.ReleasedAt(task, lastStatusChange) is not null, pullRequests))
            {
                continue;
            }
            var next = await TaskRelease.MarkAsync(s, task, lastStatusChange, now);
            var from = task.Status;
            foreach (var p in pullRequests)
            {
                await s.Tasks.AddHistoryAsync(new TaskHistoryEntry(caller.ProjectId, taskId, now, caller.Name, from, next.Status,
                    next.Assignee, $"released: {p.Repository}#{p.Number} merged as {p.MergeCommit![..7]}"));
                from = next.Status;
            }
            log.Add(await events.RecordTaskAsync(s, caller.Name, EventKinds.TaskUpdated, next));
            released.Add(new PullRequestTaskDto { Number = next.DisplayNumber, Title = next.Title, Status = next.Status, ReleasedAt = next.ReleasedAt });
        }
        return released;
    }
}
