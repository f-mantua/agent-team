using System.Text.Json.Nodes;
using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>Advisory file reservations (data-model.md FileReservation, FR-023).</summary>
public sealed class ReservationService(ITeamStore store, TimeProvider time, IIdGenerator ids, EventService events)
{
    public const int DefaultTtlMinutes = 120;
    public const int MaxTtlMinutes = 24 * 60;

    public async Task<ReservationDto> ReserveAsync(Agent caller, ReserveFilesRequest request, CancellationToken ct = default)
    {
        var patterns = (request.Patterns ?? []).Select(PatternOverlap.Normalize).Where(p => p.Length > 0).Distinct().ToList();
        if (patterns.Count is 0 or > 50)
        {
            throw TeamException.Validation("Specify 1 to 50 paths or patterns to reserve.", ("field", "patterns"));
        }
        foreach (var p in patterns)
        {
            SingleLine.Check(p, "patterns");
        }
        SingleLine.Check(request.Reason, "reason");
        var ttl = request.TtlMinutes ?? DefaultTtlMinutes;
        if (ttl is < 1 or > MaxTtlMinutes)
        {
            throw TeamException.Validation($"ttlMinutes must be between 1 and {MaxTtlMinutes}.", ("field", "ttlMinutes"));
        }
        var now = time.GetUtcNow();

        var (reservation, recorded, conflicts) = await store.WriteAsync(async s =>
        {
            var others = (await s.Reservations.ListActiveAsync(caller.ProjectId, now)).Where(r => r.Agent != caller.Name);
            var clashing = others.Where(r => r.Patterns.Any(op => patterns.Any(p => PatternOverlap.Overlaps(p, op)))).ToList();
            if (clashing.Count > 0)
            {
                // The conflict event is recorded anyway, in a separate write (below).
                return (null, (TeamEvent?)null, clashing);
            }
            var r = new FileReservation(ids.NewId(), caller.ProjectId, caller.Name, patterns, request.Reason, now.AddMinutes(ttl), null, now);
            await s.Reservations.InsertAsync(r);
            var e = await events.RecordAsync(s, caller.ProjectId, caller.Name, EventKinds.ReservationCreated, r.Id, new { patterns });
            return ((FileReservation?)r, (TeamEvent?)e, clashing);
        }, ct);

        if (reservation is null)
        {
            var e = await store.WriteAsync(s => events.RecordAsync(s, caller.ProjectId, caller.Name, EventKinds.ReservationConflict, null,
                new { patterns, with = conflicts.Select(c => c.Agent).Distinct() }), ct);
            events.Publish([e]);
            var list = new JsonArray([.. conflicts.Select(c => (JsonNode?)new JsonObject
            {
                ["agent"] = c.Agent,
                ["patterns"] = new JsonArray([.. c.Patterns.Select(p => (JsonNode?)p)]),
                ["expiresAt"] = c.ExpiresAt.ToString("O"),
            })]);
            throw TeamException.Conflict(ErrorCodes.ReservationConflict,
                $"Files already reserved by: {string.Join(", ", conflicts.Select(c => c.Agent).Distinct())}.", ("conflicts", list));
        }
        events.Publish([recorded!]);
        return ToDto(reservation, now);
    }

    public async Task ReleaseAsync(Agent caller, string id, CancellationToken ct = default)
    {
        var recorded = await store.WriteAsync(async s =>
        {
            var r = await s.Reservations.GetAsync(caller.ProjectId, id)
                ?? throw TeamException.NotFound(ErrorCodes.ReservationNotFound, $"Reservation '{id}' not found.", ("reservationId", id));
            if (r.Agent != caller.Name && !caller.IsHuman)
            {
                throw TeamException.Of(ErrorCodes.Unauthorized, "Only the reservation's owner or the human can release it.");
            }
            if (r.ReleasedAt is not null)
            {
                return null;
            }
            await s.Reservations.UpdateAsync(r with { ReleasedAt = time.GetUtcNow() });
            return await events.RecordAsync(s, caller.ProjectId, caller.Name, EventKinds.ReservationReleased, r.Id);
        }, ct);
        if (recorded is not null)
        {
            events.Publish([recorded]);
        }
    }

    public async Task<IReadOnlyList<ReservationDto>> ListAsync(Agent caller, CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        var list = await store.ReadAsync(s => s.Reservations.ListActiveAsync(caller.ProjectId, now), ct);
        return [.. list.Select(r => ToDto(r, now))];
    }

    private static ReservationDto ToDto(FileReservation r, DateTimeOffset now) => new()
    {
        Id = r.Id,
        Agent = r.Agent,
        Patterns = r.Patterns,
        Reason = r.Reason,
        ExpiresAt = r.ExpiresAt,
        ReleasedAt = r.ReleasedAt,
        CreatedAt = r.CreatedAt,
        Active = r.IsActive(now),
    };
}
