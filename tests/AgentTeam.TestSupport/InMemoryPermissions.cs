using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.TestSupport;

/// <summary>The permission requests of <see cref="InMemoryTeamStore"/>.</summary>
internal sealed class InMemoryPermissions : IPermissionRepository
{
    private Dictionary<(string ProjectId, string Id), Permission> Items { get; init; } = [];

    public InMemoryPermissions Clone() => new() { Items = new(Items) };

    public Task InsertAsync(Permission permission)
    {
        Items.Add((permission.ProjectId, permission.Id), permission);
        return Task.CompletedTask;
    }

    public Task UpdateAsync(Permission permission)
    {
        Items[(permission.ProjectId, permission.Id)] = permission;
        return Task.CompletedTask;
    }

    public Task<Permission?> GetAsync(string projectId, string id) => Task.FromResult(Items.GetValueOrDefault((projectId, id)));

    public Permission? FindByLeadQuestion(string projectId, string questionId) =>
        Items.Values.FirstOrDefault(p => p.ProjectId == projectId && p.LeadQuestionId == questionId);

    public Task<Permission?> FindByLeadQuestionAsync(string projectId, string questionId) =>
        Task.FromResult(FindByLeadQuestion(projectId, questionId));

    public Task<IReadOnlyList<Permission>> ListAsync(string projectId, bool openOnly, string? team, string? agent, int limit) =>
        Task.FromResult<IReadOnlyList<Permission>>([.. Items.Values
            .Where(p => p.ProjectId == projectId && (!openOnly || p.IsOpen()) && (team is null || p.Team == team) && (agent is null || p.Agent == agent))
            .OrderByDescending(p => p.Id, StringComparer.Ordinal).Take(limit)]);

    public Task<IReadOnlyList<Permission>> ListOpenAsync() =>
        Task.FromResult<IReadOnlyList<Permission>>([.. Items.Values.Where(p => p.IsOpen()).OrderBy(p => p.Id, StringComparer.Ordinal)]);
}
