using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>Filter for the live view (FR-026).</summary>
public sealed record EventFilter(
    string ProjectId,
    string? Team = null,
    string? Agent = null,
    string? Thread = null,
    string? Type = null,
    bool IncludeRunner = false);

/// <summary>Dispatches newly recorded events to subscribers (team watch, SSE).</summary>
public sealed class EventStream : IEventSink
{
    private readonly Lock _lock = new();
    private readonly List<Subscription> _subscriptions = [];

    public IDisposable Subscribe(EventFilter? filter, Action<EventDto> onEvent)
    {
        var sub = new Subscription(this, filter, onEvent);
        lock (_lock)
        {
            _subscriptions.Add(sub);
        }
        return sub;
    }

    public void Publish(TeamEvent teamEvent)
    {
        Subscription[] targets;
        lock (_lock)
        {
            targets = [.. _subscriptions];
        }
        if (targets.Length == 0)
        {
            return;
        }
        var dto = EventService.ToDto(teamEvent);
        foreach (var sub in targets)
        {
            if (Matches(sub.Filter, teamEvent.ProjectId, dto))
            {
                sub.OnEvent(dto);
            }
        }
    }

    /// <summary>
    /// 007: a transient event (runner.log, runner.turn): never stored, delivered only to subscribers that asked for
    /// runner events (<see cref="EventFilter.IncludeRunner"/>), and, when they filter by agent, for that agent.
    /// </summary>
    public void PublishTransient(string projectId, EventDto dto)
    {
        Subscription[] targets;
        lock (_lock)
        {
            targets = [.. _subscriptions];
        }
        foreach (var sub in targets)
        {
            if (sub.Filter is { IncludeRunner: true } && Matches(sub.Filter, projectId, dto))
            {
                sub.OnEvent(dto);
            }
        }
    }

    internal static bool Matches(EventFilter? f, string projectId, EventDto e)
    {
        if (f is null)
        {
            return true;
        }
        if (f.ProjectId != projectId)
        {
            return false;
        }
        var m = e.Message;
        if (f.Thread is not null && m?.Thread != f.Thread)
        {
            return false;
        }
        if (f.Type is not null && !string.Equals(f.Type, m is null ? e.Kind : m.Type.ToString(), StringComparison.OrdinalIgnoreCase)
            && !string.Equals(f.Type, e.Kind, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (f.Agent is not null)
        {
            var involved = e.Actor == f.Agent
                || m?.From.Split('@')[0] == f.Agent
                || m?.Recipients.Any(r => r.Split('@')[0] == f.Agent) == true;
            if (!involved)
            {
                return false;
            }
        }
        if (f.Team is not null)
        {
            var inTeam = m is null
                ? true
                : m.From.EndsWith("@" + f.Team, StringComparison.Ordinal)
                  || m.Recipients.Any(r => r.EndsWith("@" + f.Team, StringComparison.Ordinal));
            if (!inTeam)
            {
                return false;
            }
        }
        return true;
    }

    private sealed class Subscription(EventStream owner, EventFilter? filter, Action<EventDto> onEvent) : IDisposable
    {
        public EventFilter? Filter { get; } = filter;
        public Action<EventDto> OnEvent { get; } = onEvent;

        public void Dispose()
        {
            lock (owner._lock)
            {
                owner._subscriptions.Remove(this);
            }
        }
    }
}
