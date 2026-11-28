using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;
using AgentTeam.Core.Services;

namespace AgentTeam.Core.Boards;

/// <summary>Picks the project's board based on the configured provider (FR-037).</summary>
public sealed class TaskBoardResolver(ITeamStore store)
{
    private readonly LocalTaskBoard _local = new(store);

    /// <summary>Providers available in this version.</summary>
    public static bool IsAvailable(BoardProvider provider) => provider == BoardProvider.Local;

    public async Task<ITaskBoard> ForProjectAsync(string projectId, CancellationToken ct = default)
    {
        var project = await store.ReadAsync(s => s.Projects.GetAsync(projectId), ct) ?? throw ProjectService.NotFound(projectId);
        return project.BoardProvider switch
        {
            BoardProvider.Local => _local,
            _ => throw TeamException.Validation($"Board '{project.BoardProvider}' is not available in this version."),
        };
    }

    public static void EnsureAvailable(BoardConfigDto board)
    {
        if (!IsAvailable(board.Provider))
        {
            throw TeamException.Validation(
                $"Board '{board.Provider.ToString().ToLowerInvariant()}' is not available yet: in v1 use 'local'.", ("field", "board.provider"));
        }
    }
}
