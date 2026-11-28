using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>Agenti: join/ripresa, autenticazione, stato (data-model.md Agent, docs/protocol/v1.md §7).</summary>
public sealed class AgentService(ITeamStore store, TimeProvider time, ITokenService tokens, IInboxNotifier notifier, EventService events)
{
    /// <summary>Soglia oltre la quale un agente senza attività e senza attese aperte è offline.</summary>
    public static readonly TimeSpan OfflineAfter = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan TouchThrottle = TimeSpan.FromSeconds(5);

    public async Task<JoinResponse> JoinAsync(string projectId, JoinRequest request, CancellationToken ct = default)
    {
        var name = (request.Name ?? "").Trim().ToLowerInvariant();
        var role = (request.Role ?? "").Trim().ToLowerInvariant();
        var teamName = string.IsNullOrWhiteSpace(request.Team) ? Names.DefaultTeam : request.Team.Trim().ToLowerInvariant();
        Names.ValidateAgent(name);
        Names.ValidateRole(role);
        var token = tokens.NewToken();
        var now = time.GetUtcNow();

        var (agent, resumed, recorded) = await store.WriteAsync(async s =>
        {
            await RequireProjectAsync(s, projectId);
            if (await s.Teams.GetAsync(projectId, teamName) is null)
            {
                throw TeamException.NotFound(ErrorCodes.TeamNotFound,
                    $"Il team '{teamName}' non esiste. Crealo con 'team team create {teamName}'.", ("team", teamName));
            }
            var existing = await s.Agents.GetAsync(projectId, name);
            Agent result;
            if (existing is not null)
            {
                if (existing.Role != role || existing.Team != teamName)
                {
                    throw TeamException.Conflict(ErrorCodes.AgentNameConflict,
                        $"Il nome '{name}' è già usato nel progetto da un agente '{existing.Role}' del team '{existing.Team}'.",
                        ("name", name), ("role", existing.Role), ("team", existing.Team));
                }
                // Ripresa: si aggiunge una sessione, quelle esistenti (es. MCP + CLI) restano valide.
                result = existing with
                {
                    CliKind = request.CliKind,
                    LastSeenAt = now,
                    LeftAt = null,
                };
                await s.Agents.UpdateAsync(result);
                await s.Agents.AddTokenAsync(projectId, name, tokens.Hash(token), now);
            }
            else
            {
                result = new Agent(projectId, name, teamName, role, request.CliKind, tokens.Hash(token),
                    AgentStatus.Idle, now, now, null);
                await s.Agents.InsertAsync(result);
            }
            var e = await events.RecordAsync(s, projectId, name, EventKinds.AgentJoined, name,
                new { team = teamName, role, cliKind = request.CliKind, resumed = existing is not null });
            return (result, existing is not null, e);
        }, ct);

        events.Publish([recorded]);
        return new JoinResponse(ToDto(agent), token, resumed);
    }

    /// <summary>
    /// Identifica l'agente dal token nel contesto del progetto e ne aggiorna l'ultima attività.
    /// Token di un altro progetto → forbidden_project; token assente o sconosciuto → unauthorized.
    /// </summary>
    public async Task<Agent> ResolveAsync(string projectId, string? token, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            throw TeamException.Of(ErrorCodes.Unauthorized, "Token mancante: esegui 'team join' o il tool 'join'.");
        }
        var hash = tokens.Hash(token);
        var agent = await store.ReadAsync(async s =>
        {
            await RequireProjectAsync(s, projectId);
            var found = await s.Agents.FindByTokenHashAsync(projectId, hash);
            if (found is null)
            {
                var other = await s.Agents.FindProjectOfTokenAsync(hash);
                throw other is not null
                    ? TeamException.Of(ErrorCodes.ForbiddenProject, "Questo token appartiene a un altro progetto.")
                    : TeamException.Of(ErrorCodes.Unauthorized, "Token non valido: esegui di nuovo 'team join'.");
            }
            return found;
        }, ct);

        var now = time.GetUtcNow();
        if (now - agent.LastSeenAt >= TouchThrottle)
        {
            agent = agent with { LastSeenAt = now };
            var touched = agent;
            await store.WriteAsync(async s =>
            {
                var current = await s.Agents.GetAsync(projectId, touched.Name);
                if (current is not null)
                {
                    await s.Agents.UpdateAsync(current with { LastSeenAt = now });
                }
                return 0;
            }, ct);
        }
        return agent;
    }

    public async Task<AgentDto> AuthenticateAsync(string projectId, string token, CancellationToken ct = default) =>
        ToDto(await ResolveAsync(projectId, token, ct));

    public async Task<AgentDto> GetMeAsync(Agent caller, CancellationToken ct = default)
    {
        var current = await store.ReadAsync(s => s.Agents.GetAsync(caller.ProjectId, caller.Name), ct);
        return ToDto(current ?? caller);
    }

    public async Task<IReadOnlyList<AgentDto>> ListAsync(string projectId, string? team = null, CancellationToken ct = default)
    {
        var agents = await store.ReadAsync(async s =>
        {
            await RequireProjectAsync(s, projectId);
            return await s.Agents.ListAsync(projectId, team);
        }, ct);
        return [.. agents.Where(a => a.LeftAt is null).Select(ToDto)];
    }

    public async Task<AgentDto> SetStatusAsync(Agent caller, AgentStatus status, CancellationToken ct = default)
    {
        if (status is not (AgentStatus.Idle or AgentStatus.Busy))
        {
            throw TeamException.Validation("Lo stato si può impostare solo a 'idle' o 'busy'.", ("field", "status"));
        }
        var updated = await store.WriteAsync(async s =>
        {
            var current = await s.Agents.GetAsync(caller.ProjectId, caller.Name)
                ?? throw TeamException.NotFound(ErrorCodes.AgentNotFound, $"Agente '{caller.Name}' non trovato.");
            var next = current with { ManualStatus = status, LastSeenAt = time.GetUtcNow() };
            await s.Agents.UpdateAsync(next);
            return next;
        }, ct);
        return ToDto(updated);
    }

    public async Task LeaveAsync(Agent caller, CancellationToken ct = default)
    {
        var recorded = await store.WriteAsync(async s =>
        {
            var current = await s.Agents.GetAsync(caller.ProjectId, caller.Name)
                ?? throw TeamException.NotFound(ErrorCodes.AgentNotFound, $"Agente '{caller.Name}' non trovato.");
            await s.Agents.UpdateAsync(current with { LeftAt = time.GetUtcNow() });
            await s.Agents.RevokeTokensAsync(caller.ProjectId, caller.Name);
            return await events.RecordAsync(s, caller.ProjectId, caller.Name, EventKinds.AgentLeft, caller.Name);
        }, ct);
        events.Publish([recorded]);
    }

    public AgentDto ToDto(Agent a) => new()
    {
        Name = a.Name,
        Team = a.Team,
        Address = a.Address,
        Role = a.Role,
        CliKind = a.CliKind,
        Status = DeriveStatus(a),
        LastSeenAt = a.LastSeenAt,
        JoinedAt = a.JoinedAt,
    };

    public AgentStatus DeriveStatus(Agent a)
    {
        if (notifier.ActiveWaiters(a.ProjectId, a.Name) > 0)
        {
            return AgentStatus.Waiting;
        }
        if (!a.IsHuman && (a.LeftAt is not null || time.GetUtcNow() - a.LastSeenAt > OfflineAfter))
        {
            return AgentStatus.Offline;
        }
        return a.ManualStatus == AgentStatus.Busy ? AgentStatus.Busy : AgentStatus.Idle;
    }

    internal static async Task<Project> RequireProjectAsync(IStoreSession s, string projectId) =>
        await s.Projects.GetAsync(projectId) ?? throw ProjectService.NotFound(projectId);
}
