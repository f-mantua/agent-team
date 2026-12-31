using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using System.Text.Json.Nodes;
using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>
/// Event log (data-model.md Event). Events are written inside the caller's transaction
/// and published to subscribers only after the commit, with <see cref="Publish"/>.
/// </summary>
public sealed class EventService(ITeamStore store, TimeProvider time, IIdGenerator ids, EventStream sink)
{
    public async Task<TeamEvent> RecordAsync(IStoreSession session, string projectId, string actor, string kind,
        string? subjectId, object? data = null)
    {
        var json = data is null ? null : JsonSerializer.Serialize(data, TeamJson.Options);
        var teamEvent = new TeamEvent(ids.NewId(), projectId, time.GetUtcNow(), actor, kind, subjectId, json);
        await session.Events.InsertAsync(teamEvent);
        return teamEvent;
    }

    /// <summary>task.created or task.updated: the task's number, state and assignee.</summary>
    public Task<TeamEvent> RecordTaskAsync(IStoreSession session, string actor, string kind, BoardTask task) =>
        RecordAsync(session, task.ProjectId, actor, kind, task.Id,
            new { number = task.DisplayNumber, status = task.Status, assignee = task.Assignee });

    public void Publish(IEnumerable<TeamEvent> events)
    {
        foreach (var e in events)
        {
            sink.Publish(e);
        }
    }

    /// <summary>The transient kinds of the runner log: never stored, never in a replay (data-model.md, 007 R8).</summary>
    public static bool IsTransient(string kind) => kind is EventKinds.RunnerLog or EventKinds.RunnerTurn;

    /// <summary>Publishes a runner.log / runner.turn event to the streams that asked for runner events. Not stored.</summary>
    public void PublishTransient(string projectId, string actor, string kind, object data) =>
        sink.PublishTransient(projectId, new EventDto
        {
            Id = ids.NewId(),
            At = time.GetUtcNow(),
            Actor = actor,
            Kind = kind,
            SubjectId = actor,
            Data = JsonSerializer.SerializeToNode(data, TeamJson.Options)?.AsObject(),
        });

    public async Task<IReadOnlyList<EventDto>> ListAsync(string projectId, string? after, int limit)
    {
        var events = await store.ReadAsync(s => s.Events.ListAsync(projectId, after, Math.Clamp(limit, 1, 1000)));
        return [.. events.Select(ToDto)];
    }

    /// <summary>
    /// Filtered event stream (team watch, SSE): first the events already recorded after <paramref name="after"/>,
    /// then new ones in real time, with no gaps or duplicates.
    /// </summary>
    public async IAsyncEnumerable<EventDto> StreamAsync(EventFilter filter, string? after,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var channel = Channel.CreateUnbounded<EventDto>(new UnboundedChannelOptions { SingleReader = true });
        // Subscribe before re-reading the history, so no event falls in between.
        using var subscription = sink.Subscribe(filter, e => channel.Writer.TryWrite(e));

        var last = after;
        while (true)
        {
            var page = await store.ReadAsync(s => s.Events.ListAsync(filter.ProjectId, last, 500), ct);
            foreach (var e in page)
            {
                last = e.Id;
                var dto = ToDto(e);
                if (EventStream.Matches(filter, e.ProjectId, dto))
                {
                    yield return dto;
                }
            }
            if (page.Count < 500)
            {
                break;
            }
        }

        await foreach (var e in channel.Reader.ReadAllAsync(ct))
        {
            if (IsTransient(e.Kind))
            {
                // Not part of the log: it does not move the cursor of the stored events.
                yield return e;
            }
            else if (last is null || string.CompareOrdinal(e.Id, last) > 0)
            {
                last = e.Id;
                yield return e;
            }
        }
    }

    public static EventDto ToDto(TeamEvent e)
    {
        var data = e.DataJson is null ? null : JsonNode.Parse(e.DataJson)?.AsObject();
        MessageDto? message = null;
        if (e.Kind == EventKinds.MessageSent && e.DataJson is not null)
        {
            message = JsonSerializer.Deserialize<MessageDto>(e.DataJson, TeamJson.Options);
            data = null;
        }
        return new EventDto
        {
            Id = e.Id,
            At = e.At,
            Actor = e.Actor,
            Kind = e.Kind,
            SubjectId = e.SubjectId,
            Data = data,
            Message = message,
        };
    }
}
