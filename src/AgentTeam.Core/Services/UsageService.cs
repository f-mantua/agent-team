using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

public sealed class UsageService(ITeamStore store, TimeProvider time, MessagingService messaging)
{
    private const string Shared = "@claude";
    private const string Limit = "Claude five-hour limit";

    public Task ClearLimitAsync(Agent caller, CancellationToken ct)
    {
        if (!caller.IsHuman) throw TeamException.Of(ErrorCodes.Forbidden, "Only the human may clear a manual hold.");
        return store.WriteAsync(async s =>
        {
            if ((await s.Usage.HoldsAsync(caller.ProjectId)).Any(h => h.Scope == Shared && h.Hold.RetryAt == null))
                await s.Usage.ClearAsync(caller.ProjectId, Shared, Limit);
            return true;
        }, ct);
    }

    private static void Own(Agent caller, string agent, string id)
    {
        if (caller.IsHuman || agent != caller.Name)
            throw TeamException.Of(ErrorCodes.Forbidden, "Only the runner may report its own attempts.");
        if (!Ulid.TryParse(id, out _)) throw TeamException.Validation("Invalid attempt id.");
    }

    public Task<Admission> StartAsync(Agent caller, string agent, string id, AttemptStart request, CancellationToken ct)
    {
        Own(caller, agent, id);
        var p = caller.ProjectId;
        if (string.IsNullOrWhiteSpace(request.Provider) || request.Provider.Length > 40)
            throw TeamException.Validation("Unknown runner provider.");
        return store.WriteAsync(async s =>
        {
            var existing = await s.Usage.FindAsync(p, id);
            var attempt = new UsageAttempt(agent, id, request);
            if (existing != null && existing != attempt)
                throw TeamException.Validation("Attempt already used.");
            var holds = (await s.Usage.HoldsAsync(p))
                .Where(h => (h.Scope == agent || h.Scope == Shared && request.Provider == "claude") &&
                    (h.Hold.RetryAt == null || h.Hold.RetryAt > time.GetUtcNow())).Select(h => h.Hold).ToList();
            if (holds.Count > 0)
            {
                // A lost response can leave a reservation behind. Retire without a completion timestamp.
                await s.Usage.SaveAsync(p, attempt with { Finish = new(default, "deferred") });
                return new Admission(false, holds);
            }
            if (existing == null)
            {
                if (await s.Usage.OpenAsync(p, agent) != null)
                    throw TeamException.Validation("Finish the previous attempt first.");
                await s.Usage.SaveAsync(p, attempt);
            }
            return new Admission(true, []);
        }, ct);
    }

    public async Task<UsageSummary> FinishAsync(Agent caller, string agent, string id, AttemptFinish finish, CancellationToken ct)
    {
        Own(caller, agent, id);
        var p = caller.ProjectId;
        if (finish.CompletedAt == default || finish.State is not ("completed" or "failed" or "incomplete") ||
            finish.CumulativeUsd is < 0 or > 1000000000 || finish.ContextTokens is < 0 ||
            finish.Tokens is { } t && new[] { t.Input, t.Output, t.CacheWrite, t.CacheRead, t.Total }.Any(n => n is < 0 or > 10000000000))
            throw TeamException.Validation("Invalid completion.");
        MessagingService.Sent? notice = null;
        var result = await store.WriteAsync(async s =>
        {
            var a = await s.Usage.FindAsync(p, id);
            if (a == null || a.Agent != agent || a.Finish != null && a.Finish != finish)
                throw TeamException.Validation("Unknown or conflicting completion.");
            if (a.Finish == null)
            {
                if (finish.ClaudeLimit && a.Start.Provider == "claude" && finish.State == "failed" &&
                    (finish.ResetAt == null || finish.ResetAt > time.GetUtcNow()))
                {
                    var previous = (await s.Usage.HoldsAsync(p)).FirstOrDefault(h => h.Scope == Shared).Hold;
                    var active = previous != null && (previous.RetryAt == null || previous.RetryAt > time.GetUtcNow());
                    if (!active || previous!.RetryAt != null && (finish.ResetAt == null || finish.ResetAt > previous.RetryAt))
                        await s.Usage.HoldAsync(p, Shared, new(Limit, finish.ResetAt));
                    if (!active)
                    {
                        var release = finish.ResetAt is { } reset ? $"until {reset:u}" :
                            $"until confirmed with team --as human restart {agent} --clear-claude-limit";
                        notice = await messaging.InsertAsync(s, caller, new SendMessageRequest
                        {
                            To = ["human"], Type = MessageType.Status, Body = $"{Limit}. Claude runners paused {release}."
                        });
                    }
                }
                var session = finish.Session ?? a.Start.Session ?? id;
                var prior = await s.Usage.SessionAsync(p, agent, a.Start.Provider, session);
                long? baseline = prior?.HighWater ?? (a.Start.Fresh && prior == null ? 0L : null);
                long? cost = finish.CumulativeUsd is decimal usd ? (long)decimal.Round(usd * 1000000m) : null;
                long? delta = cost >= baseline ? cost - baseline : null;
                var high = prior?.HighWater is long last && !(cost > last) ? last : cost;
                await s.Usage.SaveSessionAsync(p, new(agent, a.Start.Provider, session, high, finish.ContextTokens));
                await s.Usage.SaveAsync(p, a with { Finish = finish, MicroUsd = delta });
            }
            return (await Snapshot(s, caller)).Agents[agent];
        }, ct);
        if (notice != null) messaging.Publish(notice);
        return result;
    }

    public Task<UsageSnapshot> GetAsync(Agent caller, CancellationToken ct) => store.ReadAsync(s => Snapshot(s, caller), ct);

    private async Task<UsageSnapshot> Snapshot(IStoreSession s, Agent caller)
    {
        var now = time.GetUtcNow();
        var midnight = new DateTimeOffset(now.UtcDateTime.Date);
        var hour = now.AddHours(-1);
        var p = caller.ProjectId;
        var attempts = await s.Usage.WindowAsync(p, hour < midnight ? hour : midnight);
        var latest = await s.Usage.LatestAsync(p);
        var holds = (await s.Usage.HoldsAsync(p)).Where(h => h.Hold.RetryAt == null || h.Hold.RetryAt > now).ToList();
        var names = (await s.Agents.ListAsync(p)).Where(a => !a.IsHuman && (caller.IsHuman || a.Name == caller.Name)).ToList();
        UsageSummary Summary(string? agent)
        {
            var rows = attempts.Where(a => (agent == null || agent == a.Agent) && a.Finish!.CompletedAt <= now).ToList();
            var today = rows.Where(a => a.Finish!.CompletedAt >= midnight).ToList();
            var coverage = new Dictionary<string, string>();
            long? Metric(string key, IEnumerable<long?> values, bool peak = false)
            {
                var all = values.ToList();
                var known = all.OfType<long>().ToList();
                coverage[key] = known.Count == 0 ? "unknown" : known.Count == all.Count ? "complete" : "partial";
                return known.Count == 0 ? null : peak ? known.Max() : known.Sum();
            }
            var tokens = today.Select(a => a.Finish!.Tokens).ToList();
            return new(new(Metric("input", tokens.Select(t => t?.Input)), Metric("cacheRead", tokens.Select(t => t?.CacheRead)),
                Metric("cacheWrite", tokens.Select(t => t?.CacheWrite)), Metric("output", tokens.Select(t => t?.Output)),
                Metric("total", tokens.Select(t => t?.Total))), Metric("estimatedUsd", today.Select(a => a.MicroUsd)) / 1000000m,
                Metric("contextTokens", latest.Where(l => agent == null || l.Agent == agent).Select(l => l.Context), true),
                today.Count, rows.Count(a => a.Finish!.CompletedAt > hour), coverage,
                holds.Where(h => agent == null || h.Scope == agent || h.Scope == Shared &&
                    names.Any(a => a.Name == agent && a.CliKind == CliKind.Claude)).Select(h => h.Hold).ToList());
        }
        return new(now, names.ToDictionary(a => a.Name, a => Summary(a.Name)), caller.IsHuman ? Summary(null) : null);
    }
}
