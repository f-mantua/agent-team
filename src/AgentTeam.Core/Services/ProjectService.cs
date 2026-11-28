using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>Progetti dell'istanza: inizializzazione, lettura (data-model.md Project).</summary>
public sealed class ProjectService(ITeamStore store, TimeProvider time, IIdGenerator ids, ITokenService tokens, EventService events)
{
    public async Task<InitProjectResponse> InitAsync(InitProjectRequest request, CancellationToken ct = default)
    {
        var name = (request.Name ?? "").Trim().ToLowerInvariant();
        Names.ValidateProject(name);
        var board = request.Board ?? new BoardConfigDto();
        var now = time.GetUtcNow();
        var humanToken = tokens.NewToken();

        var (project, recorded) = await store.WriteAsync(async s =>
        {
            if (await s.Projects.FindByNameAsync(name) is not null)
            {
                throw TeamException.Conflict(ErrorCodes.ProjectNameConflict,
                    $"Esiste già un progetto chiamato '{name}' su questo server. Scegli un altro nome.",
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

    internal static TeamException NotFound(string projectId) =>
        TeamException.NotFound(ErrorCodes.ProjectNotFound, $"Progetto '{projectId}' non trovato su questo server.",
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
