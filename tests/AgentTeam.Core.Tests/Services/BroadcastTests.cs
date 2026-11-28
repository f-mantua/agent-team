using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Tests.Services;

public class BroadcastTests
{
    // backend: be-lead (lead), dev-1, tester · frontend: fe-1, fe-2
    private static async Task<Team1> TwoTeamsAsync()
    {
        var t = await Team1.CreateAsync(
            ("be-lead", "lead", "backend"), ("dev-1", "dev", "backend"), ("tester", "tester", "backend"),
            ("fe-1", "dev", "frontend"), ("fe-2", "dev", "frontend"));
        await t.Core.Teams.SetLeadAsync(t["human"], "backend", "be-lead");
        return t;
    }

    [Fact]
    public async Task Agent_can_broadcast_to_own_team_excluding_self()
    {
        var t = await TwoTeamsAsync();
        var m = (await t.SendAsync("dev-1", "@backend")).Message;
        Assert.Equal(["be-lead@backend", "tester@backend"], m.Recipients);
    }

    [Fact]
    public async Task Dev_cannot_broadcast_to_other_team_or_all()
    {
        var t = await TwoTeamsAsync();
        Assert.Equal(ErrorCodes.BroadcastForbidden, (await Assert.ThrowsAsync<TeamException>(() => t.SendAsync("dev-1", "@frontend"))).Code);
        Assert.Equal(ErrorCodes.BroadcastForbidden, (await Assert.ThrowsAsync<TeamException>(() => t.SendAsync("dev-1", "@all"))).Code);
    }

    [Fact]
    public async Task Lead_can_broadcast_to_other_team()
    {
        var t = await TwoTeamsAsync();
        var m = (await t.SendAsync("be-lead", "@frontend")).Message;
        Assert.Equal(["fe-1@frontend", "fe-2@frontend"], m.Recipients);
    }

    [Fact]
    public async Task Human_at_all_reaches_every_agent_of_the_project_only()
    {
        var t = await TwoTeamsAsync();
        var other = await t.H.InitProjectAsync("other");
        await t.Core.Agents.JoinAsync(other.Project.Id, new JoinRequest { Name = "dev-1", Role = "dev" });

        var m = (await t.SendAsync("human", "@all", type: MessageType.Directive)).Message;

        Assert.Equal(["be-lead@backend", "dev-1@backend", "fe-1@frontend", "fe-2@frontend", "tester@backend"], m.Recipients.Order());
    }

    [Fact]
    public async Task Lead_at_team_resolves_to_the_lead()
    {
        var t = await TwoTeamsAsync();
        Assert.Equal(["be-lead@backend"], (await t.SendAsync("fe-1", "lead@backend")).Message.Recipients);
    }

    [Fact]
    public async Task Lead_at_team_without_lead_is_not_found()
    {
        var t = await TwoTeamsAsync();
        Assert.Equal(ErrorCodes.RecipientNotFound, (await Assert.ThrowsAsync<TeamException>(() => t.SendAsync("dev-1", "lead@frontend"))).Code);
    }

    [Fact]
    public async Task Unknown_team_is_not_found()
    {
        var t = await TwoTeamsAsync();
        Assert.Equal(ErrorCodes.RecipientNotFound, (await Assert.ThrowsAsync<TeamException>(() => t.SendAsync("be-lead", "@mobile"))).Code);
    }

    [Fact]
    public async Task Team_create_validates_and_sets_lead()
    {
        var t = await TwoTeamsAsync();
        Assert.Equal(ErrorCodes.TeamNameConflict, (await Assert.ThrowsAsync<TeamException>(() =>
            t.Core.Teams.CreateAsync(t["human"], new CreateTeamRequest { Name = "backend" }))).Code);
        Assert.Equal(ErrorCodes.ReservedName, (await Assert.ThrowsAsync<TeamException>(() =>
            t.Core.Teams.CreateAsync(t["human"], new CreateTeamRequest { Name = "all" }))).Code);
        Assert.Equal(ErrorCodes.AgentNotFound, (await Assert.ThrowsAsync<TeamException>(() =>
            t.Core.Teams.CreateAsync(t["human"], new CreateTeamRequest { Name = "mobile", Lead = "ghost" }))).Code);

        var backend = Assert.Single(await t.Core.Teams.ListAsync(t.ProjectId), x => x.Name == "backend");
        Assert.Equal("be-lead", backend.Lead);
        Assert.Equal(3, backend.Members.Count);
    }
}
