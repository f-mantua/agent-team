using System.Net.Http.Json;
using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests.Rest;

public class TeamsEndpointsTests
{
    [Fact]
    public async Task Create_and_list_teams_with_lead()
    {
        await using var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();
        var pid = init.Project.Id;
        var human = app.ClientWithToken(init.HumanToken);

        var created = await human.PostJsonAsync(Api.P(Routes.Teams, pid), new CreateTeamRequest { Name = "frontend" });
        Assert.Equal(201, (int)created.StatusCode);
        await app.JoinAsync(pid, "fe-lead", role: "lead", team: "frontend");

        var teams = await human.GetFromJsonAsync<List<TeamDto>>(Api.P(Routes.Teams, pid), TeamJson.Options);
        Assert.Equal(["default", "frontend"], teams!.Select(t => t.Name));
        Assert.Equal("fe-lead", Assert.Single(teams![1].Members).Name);

        var dup = await human.PostJsonAsync(Api.P(Routes.Teams, pid), new CreateTeamRequest { Name = "frontend" });
        await HttpAssert.ErrorAsync(dup, 409, ErrorCodes.TeamNameConflict);
    }

    [Fact]
    public async Task Broadcast_rules_are_enforced_over_rest()
    {
        await using var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();
        var pid = init.Project.Id;
        var human = app.ClientWithToken(init.HumanToken);
        await human.PostJsonAsync(Api.P(Routes.Teams, pid), new CreateTeamRequest { Name = "frontend" });
        var (dev, _) = await app.JoinAsync(pid, "dev-1");
        await app.JoinAsync(pid, "fe-1", team: "frontend");

        var res = await dev.PostJsonAsync(Api.P(Routes.Messages, pid),
            new SendMessageRequest { To = ["@all"], Type = MessageType.Info, Body = "hello" });
        await HttpAssert.ErrorAsync(res, 403, ErrorCodes.BroadcastForbidden);

        var ok = await human.PostJsonAsync(Api.P(Routes.Messages, pid),
            new SendMessageRequest { To = ["@all"], Type = MessageType.Directive, Body = "stop" });
        Assert.Equal(201, (int)ok.StatusCode);
    }
}
