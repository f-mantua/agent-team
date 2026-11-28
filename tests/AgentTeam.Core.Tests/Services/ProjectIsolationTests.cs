using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Tests.Services;

/// <summary>SC-009: two projects with same-named teams and agents never see each other.</summary>
public class ProjectIsolationTests
{
    private static async Task<(Team1 A, Team1 B)> TwinsAsync()
    {
        var a = await Team1.CreateAsync(("dev-1", "dev", "default"), ("tester", "tester", "default"));
        // Second project in the same Core, with the same names.
        var initB = await a.Core.Projects.InitAsync(new InitProjectRequest { Name = "twin" });
        var humanB = await a.Core.Agents.ResolveAsync(initB.Project.Id, initB.HumanToken);
        var dev = await a.Core.Agents.JoinAsync(initB.Project.Id, new JoinRequest { Name = "dev-1", Role = "dev" });
        var tester = await a.Core.Agents.JoinAsync(initB.Project.Id, new JoinRequest { Name = "tester", Role = "tester" });
        var b = Team1.Wrap(a.H, initB.Project.Id, new()
        {
            ["human"] = humanB,
            ["dev-1"] = await a.Core.Agents.ResolveAsync(initB.Project.Id, dev.Token),
            ["tester"] = await a.Core.Agents.ResolveAsync(initB.Project.Id, tester.Token),
        });
        return (a, b);
    }

    [Fact]
    public async Task Messages_stay_in_their_project()
    {
        var (a, b) = await TwinsAsync();
        var inA = (await a.SendAsync("dev-1", "tester", "only A", thread: "login")).Message;

        Assert.Empty(await b.Core.Messaging.InboxAsync(b["tester"]));
        Assert.Empty(await b.Core.Messaging.GetThreadAsync(b["human"], "login"));
        await Assert.ThrowsAsync<TeamException>(() => b.Core.Messaging.GetAsync(b["human"], inA.Id));
        Assert.Single(await a.Core.Messaging.InboxAsync(a["tester"]));
    }

    [Fact]
    public async Task Reply_to_a_message_of_another_project_is_not_found()
    {
        var (a, b) = await TwinsAsync();
        var inA = (await a.SendAsync("dev-1", "tester")).Message;
        var ex = await Assert.ThrowsAsync<TeamException>(() => b.SendAsync("dev-1", "tester", replyTo: inA.Id));
        Assert.Equal(ErrorCodes.MessageNotFound, ex.Code);
    }

    [Fact]
    public async Task Members_teams_and_events_are_per_project()
    {
        var (a, b) = await TwinsAsync();
        await a.Core.Teams.CreateAsync(a["human"], new CreateTeamRequest { Name = "frontend" });
        await a.Core.Agents.JoinAsync(a.ProjectId, new JoinRequest { Name = "fe-1", Role = "dev", Team = "frontend" });

        Assert.DoesNotContain(await b.Core.Agents.ListAsync(b.ProjectId), x => x.Name == "fe-1");
        Assert.DoesNotContain(await b.Core.Teams.ListAsync(b.ProjectId), x => x.Name == "frontend");
        Assert.DoesNotContain(await b.Core.Events.ListAsync(b.ProjectId, null, 1000), e => e.SubjectId == "fe-1");
        Assert.Equal(ErrorCodes.RecipientNotFound, (await Assert.ThrowsAsync<TeamException>(() => b.SendAsync("dev-1", "fe-1"))).Code);
    }

    [Fact]
    public async Task Token_of_one_project_is_forbidden_in_the_other()
    {
        var (a, b) = await TwinsAsync();
        var join = await a.Core.Agents.JoinAsync(a.ProjectId, new JoinRequest { Name = "dev-1", Role = "dev" });
        var ex = await Assert.ThrowsAsync<TeamException>(() => b.Core.Agents.ResolveAsync(b.ProjectId, join.Token));
        Assert.Equal(ErrorCodes.ForbiddenProject, ex.Code);
    }
}
