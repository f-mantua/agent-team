using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core;

public interface ISessionRepository
{
    Task<IReadOnlyList<SessionDto>> ListSessionsAsync(string project);
    Task RevokeSessionAsync(string project, string id, DateTimeOffset now);
    Task<bool> RotateAsync(string? project, string oldHash, string newHash, DateTimeOffset now, DateTimeOffset expires);
}

public sealed class SessionPolicy(ITeamStore store, ITokenService tokens, TimeProvider time, int messagesPerMinute = 60)
{
    private readonly Dictionary<(string Project,string Actor),Queue<DateTimeOffset>> messages = [];
    private readonly Dictionary<(string Hash,bool Stream),int> slots = [];

    public void CountMessage(Agent actor)
    {
        lock (messages)
        {
            var key = (actor.ProjectId,actor.Name);
            if (!messages.TryGetValue(key,out var window)) messages[key] = window = new();
            var now = time.GetUtcNow();
            while (window.TryPeek(out var oldest) && oldest <= now.AddMinutes(-1)) window.Dequeue();
            if (window.Count >= messagesPerMinute) throw Limited((int)Math.Ceiling((window.Peek().AddMinutes(1)-now).TotalSeconds));
            window.Enqueue(now);
        }
    }

    private static TeamException Limited(int seconds) =>
        TeamException.Of(ErrorCodes.RateLimited, "Capacity reached. Retry later.", ("retryAfter",seconds));

    public Task<IReadOnlyList<SessionDto>> ListAsync(Agent human, CancellationToken ct)
    {
        RequireHuman(human);
        return store.ReadAsync(s => s.Sessions.ListSessionsAsync(human.ProjectId),ct);
    }

    public Task RevokeAsync(Agent human, string id, CancellationToken ct)
    {
        RequireHuman(human);
        return store.WriteAsync(async s =>
        {
            await s.Sessions.RevokeSessionAsync(human.ProjectId,id,time.GetUtcNow());
            return 0;
        },ct);
    }

    private static void RequireHuman(Agent caller)
    {
        if (!caller.IsHuman) throw TeamException.Of(ErrorCodes.HumanOnly, "Only the human manages device sessions.");
    }

    public async Task<RenewalDto> RenewAsync(string? project, string? bearer, CancellationToken ct, Action<string>? persistAdmin = null)
    {
        var next = tokens.NewToken();
        return await store.WriteAsync(async s =>
        {
            var now = time.GetUtcNow();
            var expires = now.AddDays(30);
            if (bearer == null || !await s.Sessions.RotateAsync(project,tokens.Hash(bearer),tokens.Hash(next),now,expires))
                throw Invalid();
            // Publish before commit, so every acknowledged rotation survives a restart.
            if (project is null)
                (persistAdmin ?? throw new InvalidOperationException("Admin rotation requires private storage."))(next);
            return new RenewalDto(next,expires);
        },ct);
    }

    private static TeamException Invalid() => TeamException.Of(ErrorCodes.Unauthorized,"The session expired or was revoked.");

    public Task RequireActiveAsync(string project, string bearer, CancellationToken ct) =>
        CheckAsync(project, tokens.Hash(bearer), ct);

    private async Task CheckAsync(string project, string hash, CancellationToken ct)
    {
        var match = await store.ReadAsync(s => s.Agents.FindByTokenHashAsync(project, hash), ct);
        if (match == null || match.ExpiresAt <= time.GetUtcNow() || match.Agent.LeftAt != null)
            throw Invalid();
    }

    // Revalidate active requests against the same source as new calls, including bulk revocations and leave.
    public async Task<T> DuringAsync<T>(string project, string bearer, bool stream, CancellationToken ct,
        Func<CancellationToken,Task<T>> work)
    {
        var hash = tokens.Hash(bearer);
        var key = (hash,stream);
        lock (slots)
        {
            var count = slots.GetValueOrDefault(key);
            if (count >= 2) throw Limited(1);
            slots[key] = count + 1;
        }
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(750),time);
            await CheckAsync(project, hash, ct);
            var active = work(linked.Token);
            try
            {
                while (!active.IsCompleted)
                {
                    var tick = timer.WaitForNextTickAsync(ct).AsTask();
                    if (await Task.WhenAny(active,tick) == active || !await tick) break;
                    await CheckAsync(project, hash, ct);
                }
                var result = await active;
                // A notification can beat the next timer tick after revocation.
                await CheckAsync(project, hash, ct);
                return result;
            }
            finally
            {
                if (!active.IsCompleted)
                {
                    await linked.CancelAsync();
                    await ((Task)active).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                }
            }
        }
        finally
        {
            lock (slots) if (--slots[key] == 0) slots.Remove(key);
        }
    }
}
