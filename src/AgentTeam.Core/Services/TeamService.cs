using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;

namespace AgentTeam.Core.Services;

/// <summary>Team del progetto (data-model.md Team). Creazione e lead: US7.</summary>
public sealed class TeamService(ITeamStore store, AgentService agents)
{
    public async Task<IReadOnlyList<TeamDto>> ListAsync(string projectId, CancellationToken ct = default)
    {
        var (teams, members) = await store.ReadAsync(async s =>
        {
            if (await s.Projects.GetAsync(projectId) is null)
            {
                throw ProjectService.NotFound(projectId);
            }
            return (await s.Teams.ListAsync(projectId), await s.Agents.ListAsync(projectId));
        }, ct);

        return [.. teams.Select(t => new TeamDto
        {
            Name = t.Name,
            Lead = t.Lead,
            CreatedAt = t.CreatedAt,
            Members = [.. members.Where(m => m.Team == t.Name && m.LeftAt is null).Select(agents.ToDto)],
        })];
    }
}
