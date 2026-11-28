using System.Text;
using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Boards;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>
/// Task comments (specs/002-web-board/data-model.md TaskComment and "Comment delivery", protocol 1.1 §5a):
/// immutable remarks on a task, each delivered as one `comment` message in the task's thread.
/// </summary>
public sealed class CommentService(ITeamStore store, TimeProvider time, IIdGenerator ids, TaskBoardResolver boards,
    MessagingService messaging, EventService events)
{
    /// <summary>The conversation thread of a task's comments, e.g. "task-T-3".</summary>
    public static string ThreadOf(string taskNumber) => "task-" + taskNumber;

    /// <summary>
    /// Stores the comment and, in the same write, sends the `comment` message to the people concerned and records
    /// task.commented: if anything fails nothing is stored.
    /// </summary>
    public async Task<TaskCommentDto> AddAsync(Agent caller, string task, AddCommentRequest request, CancellationToken ct = default)
    {
        var body = (request?.Body ?? "").Trim();
        if (body.Length == 0)
        {
            throw TeamException.Validation("The comment is empty: write some text.", ("field", "body"));
        }
        if (Encoding.UTF8.GetByteCount(body) > MessagingService.MaxBodyBytes)
        {
            throw TeamException.Of(ErrorCodes.MessageTooLarge,
                "The comment exceeds 64 KB: share large content via a reference to a file or commit.", ("field", "body"));
        }
        var t = await GetTaskAsync(caller, task, ct);

        var (comment, sent, commented) = await store.WriteAsync(async s =>
        {
            var earlier = await s.Comments.ListAsync(caller.ProjectId, t.Id);
            var lead = (await s.Teams.GetAsync(caller.ProjectId, t.Team ?? Names.DefaultTeam))?.Lead;
            var recipients = Recipients(caller, t.Assignee, lead, earlier);
            MessagingService.Sent? message = null;
            if (recipients.Count > 0)
            {
                message = await messaging.InsertAsync(s, caller, new SendMessageRequest
                {
                    To = recipients,
                    Type = MessageType.Comment,
                    Body = $"[{t.DisplayNumber} {t.Title}] {body}",
                    Thread = ThreadOf(t.DisplayNumber),
                    Priority = Priority.Normal,
                    Refs = [new RefDto { Kind = RefKind.Task, Value = t.DisplayNumber }],
                });
            }
            var c = new TaskComment(caller.ProjectId, ids.NewId(), t.Id, caller.Name, body, message?.Message.Id, time.GetUtcNow());
            await s.Comments.InsertAsync(c);
            var e = await events.RecordAsync(s, caller.ProjectId, caller.Name, EventKinds.TaskCommented, t.Id,
                new { taskId = t.Id, number = t.DisplayNumber, commentId = c.Id, messageId = c.MessageId, author = c.Author });
            return (c, message, e);
        }, ct);

        if (sent is not null)
        {
            messaging.Publish(sent);
        }
        events.Publish([commented]);
        return ToDto(comment, t, sent?.Dto.Recipients ?? []);
    }

    /// <summary>The task's comments, oldest first, with the recipients of their messages.</summary>
    public async Task<IReadOnlyList<TaskCommentDto>> ListAsync(Agent caller, string task, CancellationToken ct = default)
    {
        var t = await GetTaskAsync(caller, task, ct);
        var (comments, messages, agents) = await store.ReadAsync(async s =>
        {
            var list = await s.Comments.ListAsync(caller.ProjectId, t.Id);
            var byId = new Dictionary<string, Message>(StringComparer.Ordinal);
            foreach (var id in list.Select(c => c.MessageId).OfType<string>())
            {
                if (await s.Messages.GetAsync(caller.ProjectId, id) is { } m)
                {
                    byId[id] = m;
                }
            }
            return (list, byId, (await s.Agents.ListAsync(caller.ProjectId)).ToDictionary(a => a.Name));
        }, ct);

        return [.. comments.Select(c => ToDto(c, t,
            c.MessageId is not null && messages.TryGetValue(c.MessageId, out var m)
                ? [.. m.Recipients.Select(r => agents.TryGetValue(r, out var a) ? a.Address : r)]
                : []))];
    }

    /// <summary>
    /// FR-018: assignee, lead of the task's team and earlier commenters, without the author and without duplicates;
    /// nobody left → the human, unless the human is the author (then no message at all).
    /// </summary>
    private static List<string> Recipients(Agent author, string? assignee, string? lead, IReadOnlyList<TaskComment> earlier)
    {
        var recipients = new[] { assignee, lead }
            .Concat(earlier.Select(c => c.Author))
            .OfType<string>()
            .Where(name => name != author.Name)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (recipients.Count == 0 && !author.IsHuman)
        {
            recipients.Add(Names.HumanAgent);
        }
        return recipients;
    }

    private async Task<BoardTask> GetTaskAsync(Agent caller, string task, CancellationToken ct)
    {
        var board = await boards.ForProjectAsync(caller.ProjectId, ct);
        return await board.GetAsync(caller.ProjectId, task ?? "", ct)
            ?? throw TeamException.NotFound(ErrorCodes.TaskNotFound, $"Task '{task}' not found.", ("task", task));
    }

    private static TaskCommentDto ToDto(TaskComment c, BoardTask task, IReadOnlyList<string> recipients) => new()
    {
        Id = c.Id,
        TaskId = c.TaskId,
        TaskNumber = task.DisplayNumber,
        Author = c.Author,
        Body = c.Body,
        MessageId = c.MessageId,
        Recipients = recipients,
        CreatedAt = c.CreatedAt,
    };
}
