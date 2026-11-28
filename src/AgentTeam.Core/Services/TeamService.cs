using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>Team del progetto e loro lead (data-model.md Team.lead_agent).</summary>
public sealed class TeamService(ITeamStore store, TimeProvider time, AgentService agents)
{
    public async Task<TeamDto> CreateAsync(Agent caller, CreateTeamRequest request, CancellationToken ct = default)
    {
        var name = (request.Name ?? "").Trim().ToLowerInvariant();
        Names.ValidateTeam(name);
        var lead = string.IsNullOrWhiteSpace(request.Lead) ? null : request.Lead.Trim().ToLowerInvariant();

        await store.WriteAsync(async s =>
        {
            await AgentService.RequireProjectAsync(s, caller.ProjectId);
            if (await s.Teams.GetAsync(caller.ProjectId, name) is not null)
            {
                throw TeamException.Conflict(ErrorCodes.TeamNameConflict, $"Il team '{name}' esiste già.", ("team", name));
            }
            if (lead is not null && await s.Agents.GetAsync(caller.ProjectId, lead) is null)
            {
                throw TeamException.NotFound(ErrorCodes.AgentNotFound, $"L'agente '{lead}' indicato come lead non esiste.", ("agent", lead));
            }
            await s.Teams.InsertAsync(new Team(caller.ProjectId, name, lead, time.GetUtcNow()));
            return 0;
        }, ct);
        return (await ListAsync(caller.ProjectId, ct)).Single(t => t.Name == name);
    }

    /// <summary>Imposta il lead di un team; l'agente indicato deve esistere nel progetto.</summary>
    public async Task<TeamDto> SetLeadAsync(Agent caller, string team, string? lead, CancellationToken ct = default)
    {
        if (!caller.IsHuman && caller.Role != Roles.Lead)
        {
            throw TeamException.Of(ErrorCodes.Unauthorized, "Solo l'umano o un lead può cambiare il lead di un team.");
        }
        team = team.Trim().ToLowerInvariant();
        lead = string.IsNullOrWhiteSpace(lead) ? null : lead.Trim().ToLowerInvariant();
        await store.WriteAsync(async s =>
        {
            var current = await s.Teams.GetAsync(caller.ProjectId, team)
                ?? throw TeamException.NotFound(ErrorCodes.TeamNotFound, $"Il team '{team}' non esiste.", ("team", team));
            if (lead is not null && await s.Agents.GetAsync(caller.ProjectId, lead) is null)
            {
                throw TeamException.NotFound(ErrorCodes.AgentNotFound, $"L'agente '{lead}' non esiste.", ("agent", lead));
            }
            await s.Teams.UpdateAsync(current with { Lead = lead });
            return 0;
        }, ct);
        return (await ListAsync(caller.ProjectId, ct)).Single(t => t.Name == team);
    }

    public async Task<IReadOnlyList<TeamDto>> ListAsync(string projectId, CancellationToken ct = default)
    {
        var (teams, members) = await store.ReadAsync(async s =>
        {
            await AgentService.RequireProjectAsync(s, projectId);
            return (await s.Teams.ListAsync(projectId), await s.Agents.ListAsync(projectId));
        }, ct);

        return [.. teams.Select(t => new TeamDto
        {
            Name = t.Name,
            Lead = t.Lead,
            CreatedAt = t.CreatedAt,
            Members = [.. members.Where(m => m.Team == t.Name && m.LeftAt is null && !m.IsHuman).Select(agents.ToDto)],
        })];
    }
}
