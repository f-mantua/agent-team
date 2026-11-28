using System.Text;
using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Boards;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>
/// Regole della task board (data-model.md Task): numerazione, transizioni, presa in carico atomica,
/// notifiche. La persistenza è delegata all'<see cref="ITaskBoard"/> del progetto.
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
            throw TeamException.Validation("Il titolo del task deve avere da 1 a 200 caratteri.", ("field", "title"));
        }
        if (Encoding.UTF8.GetByteCount(request.Description ?? "") > MessagingService.MaxBodyBytes)
        {
            throw TeamException.Of(ErrorCodes.MessageTooLarge, "La descrizione del task supera 64 KB.", ("field", "description"));
        }
        var board = await boards.ForProjectAsync(caller.ProjectId, ct);
        var assignee = Normalize(request.Assignee);
        var (team, dependsOn) = await store.ReadAsync(async s =>
        {
            Agent? assigned = null;
            if (assignee is not null)
            {
                assigned = await s.Agents.GetAsync(caller.ProjectId, assignee)
                    ?? throw TeamException.NotFound(ErrorCodes.AgentNotFound, $"L'agente '{assignee}' non esiste.", ("agent", assignee));
            }
            var teamName = Normalize(request.Team) ?? assigned?.Team ?? caller.Team;
            if (await s.Teams.GetAsync(caller.ProjectId, teamName) is null)
            {
                throw TeamException.NotFound(ErrorCodes.TeamNotFound, $"Il team '{teamName}' non esiste.", ("team", teamName));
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
        var task = await board.CreateAsync(draft,
            new TaskHistoryEntry(caller.ProjectId, draft.Id, now, caller.Name, null, TaskState.Todo, assignee, null), ct);

        await RecordAsync(caller, EventKinds.TaskCreated, task);
        if (assignee is not null)
        {
            await NotifyAssigneeAsync(caller, task);
        }
        return ToDto(task);
    }

    public async Task<TaskDto> GetAsync(Agent caller, string idOrNumber, CancellationToken ct = default)
    {
        var board = await boards.ForProjectAsync(caller.ProjectId, ct);
        var task = await board.GetAsync(caller.ProjectId, idOrNumber, ct) ?? throw NotFound(idOrNumber);
        return ToDto(task, await board.HistoryAsync(caller.ProjectId, task.Id, ct));
    }

    public async Task<IReadOnlyList<TaskDto>> ListAsync(Agent caller, TaskState? status = null, string? assignee = null,
        string? team = null, bool mine = false, CancellationToken ct = default)
    {
        var board = await boards.ForProjectAsync(caller.ProjectId, ct);
        var filter = new TaskFilter(status, mine ? caller.Name : Normalize(assignee), Normalize(team));
        return [.. (await board.ListAsync(caller.ProjectId, filter, ct)).Select(t => ToDto(t))];
    }

    /// <summary>Presa in carico atomica di un task libero (FR-019): diventa doing con il chiamante assegnatario.</summary>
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
        return ToDto(next);
    }

    public async Task<TaskDto> AssignAsync(Agent caller, string idOrNumber, string assignee, CancellationToken ct = default)
    {
        var name = Normalize(assignee) ?? throw TeamException.Validation("Indica l'assegnatario.", ("field", "assignee"));
        if (await store.ReadAsync(s => s.Agents.GetAsync(caller.ProjectId, name), ct) is null)
        {
            throw TeamException.NotFound(ErrorCodes.AgentNotFound, $"L'agente '{name}' non esiste.", ("agent", name));
        }
        var board = await boards.ForProjectAsync(caller.ProjectId, ct);
        var task = await board.GetAsync(caller.ProjectId, idOrNumber, ct) ?? throw NotFound(idOrNumber);
        var next = task with { Assignee = name, Version = task.Version + 1, UpdatedAt = time.GetUtcNow() };
        if (!await board.UpdateAsync(next, task.Version, History(caller, task, next, null), ct))
        {
            throw VersionConflict(task);
        }
        await RecordAsync(caller, EventKinds.TaskUpdated, next);
        await NotifyAssigneeAsync(caller, next);
        return ToDto(next);
    }

    public async Task<TaskDto> UpdateStatusAsync(Agent caller, string idOrNumber, UpdateTaskStatusRequest request, CancellationToken ct = default)
    {
        var board = await boards.ForProjectAsync(caller.ProjectId, ct);
        var task = await board.GetAsync(caller.ProjectId, idOrNumber, ct) ?? throw NotFound(idOrNumber);
        CheckVersion(task, request.ExpectedVersion);
        var to = request.Status;
        var reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();

        var allowed = task.Status == TaskState.Blocked
            ? to == (task.StatusBeforeBlocked ?? TaskState.Todo)
            : Allowed[task.Status].Contains(to);
        if (!allowed)
        {
            throw Invalid(task.Status, to);
        }
        if (to == TaskState.Blocked && reason is null)
        {
            throw TeamException.Validation("Per bloccare un task indica il motivo (reason).", ("field", "reason"));
        }

        var next = task with
        {
            Status = to,
            StatusBeforeBlocked = to == TaskState.Blocked ? task.Status : null,
            Assignee = task.Status == TaskState.Doing && to == TaskState.Todo ? null
                : to == TaskState.Doing && task.Assignee is null ? caller.Name
                : task.Assignee,
            Version = task.Version + 1,
            UpdatedAt = time.GetUtcNow(),
        };
        if (!await board.UpdateAsync(next, task.Version, History(caller, task, next, reason), ct))
        {
            throw VersionConflict(task);
        }
        await RecordAsync(caller, EventKinds.TaskUpdated, next);
        if (to is TaskState.Blocked or TaskState.Review)
        {
            await NotifyLeadAsync(caller, next, reason);
        }
        return ToDto(next);
    }

    // ---------- interni ----------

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
        var e = await store.WriteAsync(s => events.RecordAsync(s, caller.ProjectId, caller.Name, kind, task.Id,
            new { number = task.DisplayNumber, status = task.Status, assignee = task.Assignee }));
        events.Publish([e]);
    }

    private async Task NotifyAssigneeAsync(Agent caller, BoardTask task)
    {
        if (task.Assignee is null || task.Assignee == caller.Name)
        {
            return;
        }
        await messaging.SendAsync(caller, new SendMessageRequest
        {
            To = [task.Assignee],
            Type = MessageType.Task,
            Body = $"Ti è stato assegnato {task.DisplayNumber}: {task.Title}",
            Thread = task.DisplayNumber,
            Refs = [new RefDto { Kind = RefKind.Task, Value = task.DisplayNumber }],
        });
    }

    private async Task NotifyLeadAsync(Agent caller, BoardTask task, string? reason)
    {
        var lead = task.Team is null ? null : (await store.ReadAsync(s => s.Teams.GetAsync(caller.ProjectId, task.Team)))?.Lead;
        var to = lead ?? Names.HumanAgent;
        if (to == caller.Name || (to == Names.HumanAgent && caller.IsHuman))
        {
            return;
        }
        var what = task.Status == TaskState.Blocked ? $"è bloccato: {reason}" : "è pronto per la review";
        await messaging.SendAsync(caller, new SendMessageRequest
        {
            To = [to],
            Type = MessageType.Status,
            Body = $"{task.DisplayNumber} ({task.Title}) {what}",
            Thread = task.DisplayNumber,
            Priority = task.Status == TaskState.Blocked ? Priority.High : Priority.Normal,
            Refs = [new RefDto { Kind = RefKind.Task, Value = task.DisplayNumber }],
        });
    }

    private static TaskDto ToDto(BoardTask t, IReadOnlyList<TaskHistoryEntry>? history = null) => new()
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

    private static TeamException NotFound(string id) =>
        TeamException.NotFound(ErrorCodes.TaskNotFound, $"Task '{id}' non trovato.", ("task", id));

    private static TeamException Claimed(BoardTask t) =>
        TeamException.Conflict(ErrorCodes.TaskAlreadyClaimed, $"{t.DisplayNumber} è già assegnato a '{t.Assignee}'.",
            ("task", t.DisplayNumber), ("assignee", t.Assignee));

    private static TeamException Invalid(TaskState from, TaskState to) =>
        TeamException.Conflict(ErrorCodes.InvalidTransition,
            $"Transizione non ammessa: {from.ToString().ToLowerInvariant()} → {to.ToString().ToLowerInvariant()}.",
            ("from", from.ToString().ToLowerInvariant()), ("to", to.ToString().ToLowerInvariant()));

    private static TeamException VersionConflict(BoardTask t) =>
        TeamException.Conflict(ErrorCodes.VersionConflict,
            $"{t.DisplayNumber} è stato modificato nel frattempo (versione attuale {t.Version}): rileggilo e riprova.",
            ("version", t.Version));
}
