using AgentTeam.Core.Boards;
using AgentTeam.Core.Domain;
using AgentTeam.Core.Services;

namespace AgentTeam.Core.Abstractions;

/// <summary>Lookups shared by every service inside a store session.</summary>
public static class StoreSessionExtensions
{
    /// <summary>The project, or project_not_found.</summary>
    public static async Task<Project> RequireProjectAsync(this IStoreSession s, string projectId) =>
        await s.Projects.GetAsync(projectId) ?? throw ProjectService.NotFound(projectId);

    /// <summary>The task with this id or number ("T-12", "12"), or null.</summary>
    public static Task<BoardTask?> FindTaskAsync(this IStoreSession s, string projectId, string idOrNumber) =>
        LocalTaskBoard.TryParseNumber(idOrNumber, out var n)
            ? s.Tasks.GetByNumberAsync(projectId, n)
            : s.Tasks.GetAsync(projectId, idOrNumber);
}
