using AgentTeam.Core.Services;
using AgentTeam.Contracts;
using AgentTeam.Core.Testing;
using Microsoft.Extensions.Time.Testing;

namespace AgentTeam.Core.Tests;

/// <summary>Core completo su store in-memory e orologio finto, per i test dei servizi.</summary>
public sealed class CoreHarness
{
    public CoreHarness()
    {
        Time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero));
        Store = new InMemoryTeamStore();
        Core = new TeamCore(Store, Time);
    }

    public FakeTimeProvider Time { get; }
    public InMemoryTeamStore Store { get; }
    public TeamCore Core { get; }

    public async Task<InitProjectResponse> InitProjectAsync(string name = "shop") =>
        await Core.Projects.InitAsync(new InitProjectRequest { Name = name, RootPath = "/tmp/" + name });
}

/// <summary>Progetto pronto con agenti già registrati.</summary>
public sealed class Team1
{
    private Team1(CoreHarness h, string projectId, Dictionary<string, AgentTeam.Core.Domain.Agent> agents)
    {
        H = h;
        ProjectId = projectId;
        Agents = agents;
    }

    public CoreHarness H { get; }
    public TeamCore Core => H.Core;
    public string ProjectId { get; }
    public Dictionary<string, AgentTeam.Core.Domain.Agent> Agents { get; }
    public AgentTeam.Core.Domain.Agent this[string name] => Agents[name];

    /// <summary>Crea un progetto con human e gli agenti indicati come (nome, ruolo, team).</summary>
    public static Team1 Wrap(CoreHarness h, string projectId, Dictionary<string, AgentTeam.Core.Domain.Agent> agents) => new(h, projectId, agents);

    public static async Task<Team1> CreateAsync(params (string Name, string Role, string Team)[] members)
    {
        var h = new CoreHarness();
        var init = await h.InitProjectAsync();
        var pid = init.Project.Id;
        var agents = new Dictionary<string, AgentTeam.Core.Domain.Agent>
        {
            ["human"] = await h.Core.Agents.ResolveAsync(pid, init.HumanToken),
        };
        foreach (var team in members.Select(m => m.Team).Distinct().Where(t => t != "default"))
        {
            await h.Core.Teams.CreateAsync(agents["human"], new CreateTeamRequest { Name = team });
        }
        foreach (var (name, role, team) in members)
        {
            var joined = await h.Core.Agents.JoinAsync(pid, new JoinRequest { Name = name, Role = role, Team = team, CliKind = CliKind.Copilot });
            agents[name] = await h.Core.Agents.ResolveAsync(pid, joined.Token);
        }
        return new Team1(h, pid, agents);
    }

    public Task<SendResult> SendAsync(string from, string to, string body = "ciao", MessageType type = MessageType.Info,
        string? thread = null, Priority? priority = null, string? key = null, string? replyTo = null) =>
        Core.Messaging.SendAsync(this[from], new SendMessageRequest
        {
            To = to.Split(','),
            Type = type,
            Body = body,
            Thread = thread,
            Priority = priority,
            IdempotencyKey = key,
            ReplyTo = replyTo,
        });
}
