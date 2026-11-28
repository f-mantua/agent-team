using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>Agenti: autenticazione, join, stato (data-model.md Agent).</summary>
public sealed class AgentService(ITeamStore store, TimeProvider time, ITokenService tokens, IInboxNotifier notifier)
{
    /// <summary>Soglia oltre la quale un agente senza attività e senza attese aperte è offline.</summary>
    public static readonly TimeSpan OfflineAfter = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Identifica l'agente dal token nel contesto del progetto indicato.
    /// Token di un altro progetto → forbidden_project; token sconosciuto → unauthorized.
    /// </summary>
    public async Task<AgentDto> AuthenticateAsync(string projectId, string token, CancellationToken ct = default)
    {
        var agent = await ResolveAsync(projectId, token, ct);
        return ToDto(agent);
    }

    internal async Task<Agent> ResolveAsync(string projectId, string? token, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            throw TeamException.Of(ErrorCodes.Unauthorized, "Token mancante: esegui 'team join' o il tool 'join'.");
        }
        var hash = tokens.Hash(token);
        var agent = await store.ReadAsync(async s =>
        {
            if (await s.Projects.GetAsync(projectId) is null)
            {
                throw ProjectService.NotFound(projectId);
            }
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
        return agent;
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
        if (!a.IsHuman && time.GetUtcNow() - a.LastSeenAt > OfflineAfter)
        {
            return AgentStatus.Offline;
        }
        return a.ManualStatus == AgentStatus.Busy ? AgentStatus.Busy : AgentStatus.Idle;
    }
}
