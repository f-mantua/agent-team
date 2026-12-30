using System.Text;
using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Boards;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>
/// Task board rules (data-model.md Task): numbering, transitions, atomic claim,
/// notifications. Persistence is delegated to the project's <see cref="ITaskBoard"/>.
/// </summary>
public sealed class TaskService(ITeamStore store, TimeProvider time, IIdGenerator ids, TaskBoardResolver boards,
    MessagingService messaging, EventService events)
{
    private static readonly Dictionary<TaskState, TaskState[]> Allowed = new()
    {
        [TaskState.Todo] = [TaskState.Doing, TaskState.Blocked],
        [TaskState.Doing] = [TaskState.Review, TaskState.Todo, TaskState.Blocked],
        [TaskState.Review] = [TaskState.Done, TaskState.Doing, TaskState.Blocked],
        [TaskState.Done] = [TaskState.Todo],
        [TaskState.Blocked] = [],
    };

    public async Task<TaskDto> CreateAsync(Agent caller, CreateTaskRequest request, CancellationToken ct = default)
    {
        var title = (request.Title ?? "").Trim();
        if (title.Length is 0 or > 200)
        {
            throw TeamException.Validation("The task title must be 1 to 200 characters long.", ("field", "title"));
        }
        SingleLine.Check(title, "title");
        SingleLine.Check(request.ExternalId, "externalId");
        SingleLine.Check(request.ExternalUrl, "externalUrl");
        MessageRules.CheckRefsSingleLine(request.Refs);
        if (Encoding.UTF8.GetByteCount(request.Description ?? "") > MessageRules.MaxBodyBytes)
        {
            throw TeamException.Of(ErrorCodes.MessageTooLarge, "The task description exceeds 64 KB.", ("field", "description"));
        }
        var board = await boards.ForProjectAsync(caller.ProjectId, ct);
        var assignee = Normalize(request.Assignee);
        var (team, dependsOn) = await store.ReadAsync(async s =>
        {
            Agent? assigned = null;
            if (assignee is not null)
            {
                assigned = await s.Agents.GetAsync(caller.ProjectId, assignee)
                    ?? throw TeamException.NotFound(ErrorCodes.AgentNotFound, $"Agent '{assignee}' does not exist.", ("agent", assignee));
            }
            var teamName = Normalize(request.Team) ?? assigned?.Team ?? caller.Team;
            if (await s.Teams.GetAsync(caller.ProjectId, teamName) is null)
            {
                throw TeamException.NotFound(ErrorCodes.TeamNotFound, $"Team '{teamName}' does not exist.", ("team", teamName));
            }
            var deps = new List<string>();
            foreach (var d in request.DependsOn ?? [])
            {
                var dep = await board.GetAsync(caller.ProjectId, d, ct) ?? throw NotFound(d);
                deps.Add(dep.Id);
            }
            return (teamName, deps);
        }, ct);

        var now = time.GetUtcNow();
        var draft = new BoardTask(ids.NewId(), caller.ProjectId, 0, title, request.Description ?? "", TaskState.Todo, null,
            assignee, team, caller.Name, dependsOn, [.. (request.Refs ?? []).Select(r => r.ToDomain())],
            request.ExternalId, request.ExternalUrl, 1, now, now);
        if (assignee != null && assignee != caller.Name) messaging.ReserveNotification(caller);
        var task = await board.CreateAsync(draft,
            new TaskHistoryEntry(caller.ProjectId, draft.Id, now, caller.Name, null, TaskState.Todo, assignee, null), ct);

        await RecordAsync(caller, EventKinds.TaskCreated, task);
        if (assignee is not null)
        {
            await NotifyAssigneeAsync(caller, task);
        }
        return ToDto(task, lastStatusChange: null);
    }

    public async Task<TaskDto> GetAsync(Agent caller, string idOrNumber, CancellationToken ct = default)
    {
        var board = await boards.ForProjectAsync(caller.ProjectId, ct);
        var task = await board.GetAsync(caller.ProjectId, idOrNumber, ct) ?? throw NotFound(idOrNumber);
        var history = await board.HistoryAsync(caller.ProjectId, task.Id, ct);
        return (await PullRequestsAsync(caller, ct)).AddTo(ToDto(task, LastStatusChange(task, history), history));
    }

    public async Task<IReadOnlyList<TaskDto>> ListAsync(Agent caller, TaskState? status = null, string? assignee = null,
        string? team = null, bool mine = false, CancellationToken ct = default)
    {
        var board = await boards.ForProjectAsync(caller.ProjectId, ct);
        var filter = new TaskFilter(status, mine ? caller.Name : Normalize(assignee), Normalize(team));
        var tasks = await board.ListAsync(caller.ProjectId, filter, ct);
        var changes = await board.LastStatusChangesAsync(caller.ProjectId, ct);
        var pullRequests = await PullRequestsAsync(caller, ct);
        return [.. tasks.Select(t => pullRequests.AddTo(ToDto(t, changes.GetValueOrDefault(t.Id))))];
    }

    /// <summary>Atomic claim of an unassigned task (FR-019): it becomes doing, with the caller as assignee.</summary>
    public async Task<TaskDto> ClaimAsync(Agent caller, string idOrNumber, int? expectedVersion = null, CancellationToken ct = default)
    {
        var board = await boards.ForProjectAsync(caller.ProjectId, ct);
        var task = await board.GetAsync(caller.ProjectId, idOrNumber, ct) ?? throw NotFound(idOrNumber);
        if (task.Assignee is not null && task.Assignee != caller.Name)
        {
            throw Claimed(task);
        }
        if (task.Status != TaskState.Todo)
        {
            throw Invalid(task.Status, TaskState.Doing);
        }
        CheckVersion(task, expectedVersion);
        var next = task with { Assignee = caller.Name, Status = TaskState.Doing, Version = task.Version + 1, UpdatedAt = time.GetUtcNow() };
        var entry = History(caller, task, next, null);
        if (!await board.UpdateAsync(next, task.Version, entry, ct))
        {
            var current = await board.GetAsync(caller.ProjectId, task.Id, ct) ?? throw NotFound(idOrNumber);
            throw current.Assignee is not null && current.Assignee != caller.Name ? Claimed(current) : VersionConflict(current);
        }
        await RecordAsync(caller, EventKinds.TaskUpdated, next);
        return (await PullRequestsAsync(caller, ct)).AddTo(ToDto(next, entry));
    }

    public async Task<TaskDto> AssignAsync(Agent caller, string idOrNumber, string assignee, CancellationToken ct = default, int? expectedVersion = null)
    {
        var name = Normalize(assignee) ?? throw TeamException.Validation("Specify the assignee.", ("field", "assignee"));
        if (await store.ReadAsync(s => s.Agents.GetAsync(caller.ProjectId, name), ct) is null)
        {
            throw TeamException.NotFound(ErrorCodes.AgentNotFound, $"Agent '{name}' does not exist.", ("agent", name));
        }
        var board = await boards.ForProjectAsync(caller.ProjectId, ct);
        var task = await board.GetAsync(caller.ProjectId, idOrNumber, ct) ?? throw NotFound(idOrNumber);
        CheckVersion(task, expectedVersion);
        if (name != caller.Name) messaging.ReserveNotification(caller);
        var next = task with { Assignee = name, Version = task.Version + 1, UpdatedAt = time.GetUtcNow() };
        if (!await board.UpdateAsync(next, task.Version, History(caller, task, next, null), ct))
        {
            throw VersionConflict(task);
        }
        await RecordAsync(caller, EventKinds.TaskUpdated, next);
        await NotifyAssigneeAsync(caller, next);
        var dto = ToDto(next, LastStatusChange(next, await board.HistoryAsync(caller.ProjectId, next.Id, ct)));
        return (await PullRequestsAsync(caller, ct)).AddTo(dto);
    }

    public async Task<TaskDto> UpdateStatusAsync(Agent caller, string idOrNumber, UpdateTaskStatusRequest request, CancellationToken ct = default)
    {
        var board = await boards.ForProjectAsync(caller.ProjectId, ct);
        var task = await board.GetAsync(caller.ProjectId, idOrNumber, ct) ?? throw NotFound(idOrNumber);
        CheckVersion(task, request.ExpectedVersion);
        var to = request.Status;
        var reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        SingleLine.Check(reason, "reason");

        var allowed = task.Status == TaskState.Blocked
            ? to == (task.StatusBeforeBlocked ?? TaskState.Todo)
            : Allowed[task.Status].Contains(to);
        if (!allowed)
        {
            throw Invalid(task.Status, to);
        }
        if (to == TaskState.Blocked && reason is null)
        {
            throw TeamException.Validation("To block a task, give the reason (reason).", ("field", "reason"));
        }

        var next = task with
        {
            Status = to,
            StatusBeforeBlocked = to == TaskState.Blocked ? task.Status : null,
            ReleasedAt = null,
            Assignee = task.Status == TaskState.Doing && to == TaskState.Todo ? null
                : to == TaskState.Doing && task.Assignee is null ? caller.Name
                : task.Assignee,
            Version = task.Version + 1,
            UpdatedAt = time.GetUtcNow(),
        };
        string? recipient = null;
        if (to is TaskState.Blocked or TaskState.Review)
        {
            var lead = task.Team is null ? null : (await store.ReadAsync(s => s.Teams.GetAsync(caller.ProjectId, task.Team), ct))?.Lead;
            var target = lead ?? Names.HumanAgent;
            if (target != caller.Name && !(target == Names.HumanAgent && caller.IsHuman))
            {
                messaging.ReserveNotification(caller);
                recipient = target;
            }
        }
        var entry = History(caller, task, next, reason);
        if (!await board.UpdateAsync(next, task.Version, entry, ct))
        {
            throw VersionConflict(task);
        }
        await RecordAsync(caller, EventKinds.TaskUpdated, next);
        if (recipient != null)
        {
            await NotifyLeadAsync(caller, next, reason, recipient);
        }
        return (await PullRequestsAsync(caller, ct)).AddTo(ToDto(next, entry));
    }

    // ---------- internals ----------

    private Task<ProjectPullRequests> PullRequestsAsync(Agent caller, CancellationToken ct) =>
        store.ReadAsync(s => ProjectPullRequests.LoadAsync(s, caller.ProjectId), ct);

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();

    private TaskHistoryEntry History(Agent caller, BoardTask from, BoardTask to, string? reason) =>
        new(caller.ProjectId, from.Id, time.GetUtcNow(), caller.Name, from.Status, to.Status, to.Assignee, reason);

    private static void CheckVersion(BoardTask task, int? expected)
    {
        if (expected is not null && expected != task.Version)
        {
            throw VersionConflict(task);
        }
    }

    private async Task RecordAsync(Agent caller, string kind, BoardTask task)
    {
        var e = await store.WriteAsync(s => events.RecordTaskAsync(s, caller.Name, kind, task));
        events.Publish([e]);
    }

    private async Task NotifyAssigneeAsync(Agent caller, BoardTask task)
    {
        if (task.Assignee is null || task.Assignee == caller.Name)
        {
            return;
        }
        await messaging.NotifyAsync(caller, new SendMessageRequest
        {
            To = [task.Assignee],
            Type = MessageType.Task,
            Body = $"You have been assigned {task.DisplayNumber}: {task.Title}",
            Thread = task.DisplayNumber,
            Refs = [new RefDto { Kind = RefKind.Task, Value = task.DisplayNumber }],
        });
    }

    private async Task NotifyLeadAsync(Agent caller, BoardTask task, string? reason, string to)
    {
        var what = task.Status == TaskState.Blocked ? $"is blocked: {reason}" : "is ready for review";
        await messaging.NotifyAsync(caller, new SendMessageRequest
        {
            To = [to],
            Type = MessageType.Status,
            Body = $"{task.DisplayNumber} ({task.Title}) {what}",
            Thread = task.DisplayNumber,
            Priority = task.Status == TaskState.Blocked ? Priority.High : Priority.Normal,
            Refs = [new RefDto { Kind = RefKind.Task, Value = task.DisplayNumber }],
        });
    }

    /// <summary>The last status-changing entry of the history (null if none, e.g. for a task just created).</summary>
    private static TaskHistoryEntry? LastStatusChange(BoardTask task, IReadOnlyList<TaskHistoryEntry>? history) =>
        history?.LastOrDefault(h => h.TaskId == task.Id && h.IsStatusChange);

    /// <summary>
    /// Task → DTO. <paramref name="lastStatusChange"/> gives statusChangedAt (task creation if null) and, while the
    /// task is blocked, blockedReason (data-model.md Task.statusChangedAt, Task.blockedReason).
    /// </summary>
    internal static TaskDto ToDto(BoardTask t, TaskHistoryEntry? lastStatusChange, IReadOnlyList<TaskHistoryEntry>? history = null) => new()
    {
        Id = t.Id,
        Number = t.DisplayNumber,
        Title = t.Title,
        Description = t.Description,
        Status = t.Status,
        Assignee = t.Assignee,
        Team = t.Team,
        CreatedBy = t.CreatedBy,
        DependsOn = t.DependsOn,
        Refs = [.. t.Refs.Select(r => r.ToDto())],
        ExternalId = t.ExternalId,
        ExternalUrl = t.ExternalUrl,
        Version = t.Version,
        CreatedAt = t.CreatedAt,
        UpdatedAt = t.UpdatedAt,
        StatusChangedAt = lastStatusChange?.At ?? t.CreatedAt,
        BlockedReason = t.Status == TaskState.Blocked && lastStatusChange?.ToStatus == TaskState.Blocked ? lastStatusChange.Reason : null,
        ReleasedAt = TaskRelease.ReleasedAt(t, lastStatusChange),
        History = history?.Select(h => new TaskHistoryEntryDto
        {
            At = h.At,
            Actor = h.Actor,
            FromStatus = h.FromStatus,
            ToStatus = h.ToStatus,
            Assignee = h.Assignee,
            Reason = h.Reason,
        }).ToList(),
    };

    internal static TeamException NotFound(string id) =>
        TeamException.NotFound(ErrorCodes.TaskNotFound, $"Task '{id}' not found.", ("task", id));

    private static TeamException Claimed(BoardTask t) =>
        TeamException.Conflict(ErrorCodes.TaskAlreadyClaimed, $"{t.DisplayNumber} is already assigned to '{t.Assignee}'.",
            ("task", t.DisplayNumber), ("assignee", t.Assignee));

    private static TeamException Invalid(TaskState from, TaskState to) =>
        TeamException.Conflict(ErrorCodes.InvalidTransition,
            $"Transition not allowed: {from.ToString().ToLowerInvariant()} → {to.ToString().ToLowerInvariant()}.",
            ("from", from.ToString().ToLowerInvariant()), ("to", to.ToString().ToLowerInvariant()));

    private static TeamException VersionConflict(BoardTask t) =>
        TeamException.Conflict(ErrorCodes.VersionConflict,
            $"{t.DisplayNumber} was modified in the meantime (current version {t.Version}): re-read it and try again.",
            ("version", t.Version));
}
