using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Boards;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>Projects of the instance: initialization, reads (data-model.md Project).</summary>
public sealed class ProjectService(ITeamStore store, TimeProvider time, IIdGenerator ids, ITokenService tokens, EventService events)
{
    public async Task<InitProjectResponse> InitAsync(InitProjectRequest request, CancellationToken ct = default)
    {
        var name = (request.Name ?? "").Trim().ToLowerInvariant();
        Names.ValidateProject(name);
        SingleLine.Check(request.RootPath, "rootPath");
        var board = request.Board ?? new BoardConfigDto();
        TaskBoardResolver.EnsureAvailable(board);
        var now = time.GetUtcNow();
        var humanToken = tokens.NewToken();

        var (project, recorded) = await store.WriteAsync(async s =>
        {
            if (await s.Projects.FindByNameAsync(name) is not null)
            {
                throw TeamException.Conflict(ErrorCodes.ProjectNameConflict,
                    $"A project named '{name}' already exists on this server. Choose another name.",
                    ("name", name), ("suggestion", await SuggestNameAsync(s, name)));
            }
            var p = new Project(ids.NewId(), name, request.RootPath, board.Provider,
                board.Settings ?? new Dictionary<string, string>(), now);
            await s.Projects.InsertAsync(p);
            await s.Teams.InsertAsync(new Team(p.Id, Names.DefaultTeam, null, now));
            await s.Agents.InsertAsync(new Agent(p.Id, Names.HumanAgent, Names.DefaultTeam, Roles.Human, CliKind.Human,
                tokens.Hash(humanToken), AgentStatus.Idle, now, now, null));
            var e = await events.RecordAsync(s, p.Id, Names.HumanAgent, EventKinds.ProjectInitialized, p.Id,
                new { name = p.Name, board = board.Provider });
            return (p, e);
        }, ct);

        events.Publish([recorded]);
        return new InitProjectResponse(project.ToDto(), humanToken);
    }

    public async Task<ProjectDto> GetAsync(string projectId, CancellationToken ct = default)
    {
        var project = await store.ReadAsync(s => s.Projects.GetAsync(projectId), ct);
        return (project ?? throw NotFound(projectId)).ToDto();
    }

    public async Task<IReadOnlyList<ProjectDto>> ListAsync(CancellationToken ct = default)
    {
        var projects = await store.ReadAsync(s => s.Projects.ListAsync(), ct);
        return [.. projects.Select(p => p.ToDto())];
    }

    /// <summary>Changes the project's board. Human or a lead only.</summary>
    public async Task<ProjectDto> UpdateBoardAsync(Agent caller, BoardConfigDto board, CancellationToken ct = default)
    {
        if (!caller.IsHuman && caller.Role != Roles.Lead)
        {
            throw TeamException.Of(ErrorCodes.Unauthorized, "Only the human or a lead can change the project's board.");
        }
        TaskBoardResolver.EnsureAvailable(board);
        var updated = await store.WriteAsync(async s =>
        {
            var current = await s.RequireProjectAsync(caller.ProjectId);
            var next = current with
            {
                BoardProvider = board.Provider,
                BoardSettings = board.Settings ?? new Dictionary<string, string>(),
            };
            await s.Projects.UpdateAsync(next);
            return next;
        }, ct);
        return updated.ToDto();
    }

    internal static TeamException NotFound(string projectId) =>
        TeamException.NotFound(ErrorCodes.ProjectNotFound, $"Project '{projectId}' not found on this server.",
            ("projectId", projectId));

    private static async Task<string> SuggestNameAsync(IStoreSession s, string name)
    {
        for (var i = 2; ; i++)
        {
            var candidate = $"{name}-{i}";
            if (await s.Projects.FindByNameAsync(candidate) is null)
            {
                return candidate;
            }
        }
    }
}
