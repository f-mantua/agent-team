using System.Text.Json;
using System.Text.Json.Nodes;
using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>
/// Registro eventi (data-model.md Event). Gli eventi si scrivono dentro la transazione del chiamante
/// e si pubblicano ai sottoscrittori solo dopo il commit, con <see cref="Publish"/>.
/// </summary>
public sealed class EventService(ITeamStore store, TimeProvider time, IIdGenerator ids, IEventSink sink)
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
