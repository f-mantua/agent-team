using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;
using AgentTeam.Core.Services;

namespace AgentTeam.Core.Boards;

/// <summary>Sceglie la board del progetto in base al provider configurato (FR-037).</summary>
public sealed class TaskBoardResolver(ITeamStore store)
{
    private readonly LocalTaskBoard _local = new(store);

    /// <summary>Provider disponibili in questa versione.</summary>
    public static bool IsAvailable(BoardProvider provider) => provider == BoardProvider.Local;

    public async Task<ITaskBoard> ForProjectAsync(string projectId, CancellationToken ct = default)
    {
        var project = await store.ReadAsync(s => s.Projects.GetAsync(projectId), ct) ?? throw ProjectService.NotFound(projectId);
        return project.BoardProvider switch
        {
            BoardProvider.Local => _local,
            _ => throw TeamException.Validation($"La board '{project.BoardProvider}' non è disponibile in questa versione."),
        };
    }

    public static void EnsureAvailable(BoardConfigDto board)
    {
        if (!IsAvailable(board.Provider))
        {
            throw TeamException.Validation(
                $"La board '{board.Provider.ToString().ToLowerInvariant()}' non è ancora disponibile: in v1 usa 'local'.", ("field", "board.provider"));
        }
    }
}
