using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>The human's web board (specs/002-web-board): board links and, later, the board view and feed.</summary>
public sealed class BoardService(ITeamStore store, TimeProvider time, ITokenService tokens)
{
    /// <summary>
    /// A new revocable board token for the human (kind board, research.md R2) and the link that carries it in the
    /// fragment: <paramref name="serverUrl"/>/board/{projectId}#token=….
    /// </summary>
    public async Task<BoardAccessDto> CreateAccessAsync(Agent caller, string serverUrl, CancellationToken ct = default)
    {
        RequireHuman(caller);
        var token = tokens.NewToken();
        await store.WriteAsync(async s =>
        {
            await s.Agents.AddTokenAsync(caller.ProjectId, caller.Name, tokens.Hash(token), time.GetUtcNow(), TokenKind.Board);
            return 0;
        }, ct);
        var page = Routes.Fill(Routes.BoardPage, ("projectId", caller.ProjectId));
        return new BoardAccessDto(token, $"{serverUrl.TrimEnd('/')}{page}#token={token}");
    }

    /// <summary>Revokes every board token of the project; the human's session tokens stay valid.</summary>
    public async Task RevokeAccessAsync(Agent caller, CancellationToken ct = default)
    {
        RequireHuman(caller);
        await store.WriteAsync(async s =>
        {
            await s.Agents.RevokeTokensAsync(caller.ProjectId, caller.Name, TokenKind.Board);
            return 0;
        }, ct);
    }

    /// <summary>
    /// Everything the board page needs at open (data-model.md BoardView), from one store read. Human only.
    /// Reads only: no receipt is marked delivered or acknowledged (FR-027).
    /// </summary>
    public async Task<BoardViewDto> GetViewAsync(Agent caller, CancellationToken ct = default)
    {
        RequireHuman(caller);
        var snapshot = await store.ReadAsync(async s => new Snapshot(
            await AgentService.RequireProjectAsync(s, caller.ProjectId),
            await s.Events.LastIdAsync(caller.ProjectId),
            await s.Teams.ListAsync(caller.ProjectId),
            await s.Tasks.ListAsync(caller.ProjectId, new TaskFilter()),
            await s.Tasks.ListLastStatusChangesAsync(caller.ProjectId)), ct);

        var tasksById = snapshot.Tasks.ToDictionary(t => t.Id, StringComparer.Ordinal);
        return new BoardViewDto
        {
            Project = snapshot.Project.ToDto(),
            GeneratedAt = time.GetUtcNow(),
            LastEventId = snapshot.LastEventId,
            Teams = [.. snapshot.Teams.Select(t => new BoardTeamDto(t.Name, t.Lead))],
            Tasks = [.. snapshot.Tasks.Select(t => ToBoardTask(t, snapshot.StatusChanges.GetValueOrDefault(t.Id), tasksById))],
        };
    }

    private sealed record Snapshot(
        Project Project,
        string? LastEventId,
        IReadOnlyList<Team> Teams,
        IReadOnlyList<BoardTask> Tasks,
        IReadOnlyDictionary<string, TaskHistoryEntry> StatusChanges);

    private static BoardTaskDto ToBoardTask(BoardTask task, TaskHistoryEntry? lastStatusChange, Dictionary<string, BoardTask> tasksById) =>
        new(TaskService.ToDto(task, lastStatusChange))
        {
            OpenDependencies = [.. task.DependsOn
                .Select(id => tasksById.GetValueOrDefault(id))
                .Where(d => d is not null && d.Status != TaskState.Done)
                .Select(d => d!.DisplayNumber)],
        };

    internal static void RequireHuman(Agent caller)
    {
        if (!caller.IsHuman)
        {
            throw TeamException.Of(ErrorCodes.HumanOnly,
                "Only the human can use the web board. Run 'team board --web' as the human in the project folder.");
        }
    }
}
