using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using System.Text.Json.Nodes;
using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>
/// Registro eventi (data-model.md Event). Gli eventi si scrivono dentro la transazione del chiamante
/// e si pubblicano ai sottoscrittori solo dopo il commit, con <see cref="Publish"/>.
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

    public void Publish(IEnumerable<TeamEvent> events)
    {
        foreach (var e in events)
        {
            sink.Publish(e);
        }
    }

    public async Task<IReadOnlyList<EventDto>> ListAsync(string projectId, string? after, int limit)
    {
        var events = await store.ReadAsync(s => s.Events.ListAsync(projectId, after, Math.Clamp(limit, 1, 1000)));
        return [.. events.Select(ToDto)];
    }

    /// <summary>
    /// Flusso eventi filtrato (team watch, SSE): prima gli eventi già registrati dopo <paramref name="after"/>,
    /// poi quelli nuovi in tempo reale, senza buchi né duplicati.
    /// </summary>
    public async IAsyncEnumerable<EventDto> StreamAsync(EventFilter filter, string? after,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var channel = Channel.CreateUnbounded<EventDto>(new UnboundedChannelOptions { SingleReader = true });
        // Ci si iscrive prima di rileggere lo storico, così nessun evento cade nel mezzo.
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
            if (last is null || string.CompareOrdinal(e.Id, last) > 0)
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
