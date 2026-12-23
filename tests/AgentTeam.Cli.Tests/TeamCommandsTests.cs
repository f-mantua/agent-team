using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests;

public class TeamCommandsTests
{
    [Fact]
    public async Task Team_create_with_lead_and_join_into_the_team()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("fe-lead", "lead");

        var created = (await h.RunAsync("team", "create", "frontend", "--lead", "fe-lead", "--json")).Json<TeamDto>();
        var human = await h.RunAsync("team", "create", "backend");
        await h.JoinAsync("fe-1", team: "frontend");
        var join = (await h.RunAsync("join", "fe-1", "--role", "dev", "--team", "frontend", "--json")).Json<JoinResponse>();
        var members = (await h.RunAsync("members", "--team", "frontend", "--json")).Json<List<AgentDto>>();

        Assert.Equal("frontend", created.Name);
        Assert.Equal("fe-lead", created.Lead);
        Assert.Equal(0, human.ExitCode);
        Assert.Contains("backend", human.Out);
        Assert.Equal("fe-1@frontend", join.Agent.Address);
        Assert.Contains(members, a => a.Name == "fe-1");
    }

    [Fact]
    public async Task Team_lead_sets_the_lead_of_an_existing_team()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("boss", "lead");
        await h.JoinAsync("dev-1");

        var set = (await h.RunAsync("team", "lead", "default", "boss", "--json")).Json<TeamDto>();
        var human = await h.RunAsync("team", "lead", "default", "boss");
        var byDev = await h.RunAsync("--as", "dev-1", "team", "lead", "default", "dev-1");
        var unknown = await h.RunAsync("team", "lead", "nope", "boss");

        Assert.Equal("boss", set.Lead);
        Assert.Contains("boss", human.Out);
        Assert.Equal(3, byDev.ExitCode);
        Assert.Equal(4, unknown.ExitCode);
    }

    [Fact]
    public async Task Team_create_errors()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();

        var duplicate = await h.RunAsync("team", "create", "default");
        var noLead = await h.RunAsync("team", "create", "frontend", "--lead", "ghost");

        Assert.Equal(5, duplicate.ExitCode);
        Assert.StartsWith("error[team_name_conflict]", duplicate.Error);
        Assert.Equal(4, noLead.ExitCode);
        Assert.StartsWith("error[agent_not_found]", noLead.Error);
    }

    [Fact]
    public async Task Send_at_all_from_human_reaches_every_agent_but_not_from_a_dev()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("fe-lead", "lead");
        await h.RunAsync("team", "create", "frontend", "--lead", "fe-lead");
        await h.JoinAsync("dev-1");
        await h.JoinAsync("fe-1", "dev", "frontend");

        var directive = (await h.RunAsync("send", "@all", "logout first", "--type", "directive", "--json")).Json<MessageDto>();
        var fromDev = await h.RunAsync("--as", "dev-1", "send", "@all", "hello everyone");
        var feInbox = (await h.RunAsync("--as", "fe-1", "inbox", "--json")).Json<List<MessageDto>>();

        Assert.Equal(["dev-1@default", "fe-1@frontend", "fe-lead@default"], directive.Recipients.Order());
        Assert.Equal(3, fromDev.ExitCode);
        Assert.StartsWith("error[broadcast_forbidden]", fromDev.Error);
        Assert.Equal(MessageType.Directive, Assert.Single(feInbox).Type);
    }
}
