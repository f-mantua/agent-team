using AgentTeam.Core.Services;
using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Testing;
using Microsoft.Extensions.Time.Testing;

namespace AgentTeam.Core.Tests;

/// <summary>Full Core on an in-memory store and a fake clock, for service tests.</summary>
public sealed class CoreHarness
{
    /// <param name="wrap">Optional decorator around the in-memory store (e.g. to inject failures).</param>
    public CoreHarness(Func<ITeamStore, ITeamStore>? wrap = null)
    {
        Time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero));
        var store = new InMemoryTeamStore();
        Store = wrap is null ? store : wrap(store);
        Core = new TeamCore(Store, Time);
    }

    public FakeTimeProvider Time { get; }
    public ITeamStore Store { get; }
    public TeamCore Core { get; }

    public async Task<InitProjectResponse> InitProjectAsync(string name = "shop") =>
        await Core.Projects.InitAsync(new InitProjectRequest { Name = name, RootPath = "/tmp/" + name });
}

/// <summary>A ready project with agents already registered.</summary>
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

    /// <summary>Creates a project with human and the agents given as (name, role, team).</summary>
    public static Team1 Wrap(CoreHarness h, string projectId, Dictionary<string, AgentTeam.Core.Domain.Agent> agents) => new(h, projectId, agents);

    public static Task<Team1> CreateAsync(params (string Name, string Role, string Team)[] members) =>
        CreateAsync(new CoreHarness(), members);

    public static async Task<Team1> CreateAsync(CoreHarness h, params (string Name, string Role, string Team)[] members)
    {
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

    public Task<SendResult> SendAsync(string from, string to, string body = "hello", MessageType type = MessageType.Info,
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
