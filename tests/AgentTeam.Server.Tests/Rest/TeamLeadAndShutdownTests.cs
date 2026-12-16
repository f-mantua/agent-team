using System.Diagnostics;
using System.Net.Http.Json;
using AgentTeam.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AgentTeam.Server.Tests.Rest;

public class TeamLeadAndShutdownTests
{
    [Fact]
    public async Task Put_team_lead_sets_the_lead_of_an_existing_team()
    {
        await using var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();
        var pid = init.Project.Id;
        var human = app.ClientWithToken(init.HumanToken);
        await app.JoinAsync(pid, "tl", role: "lead");

        var res = await human.PutAsJsonAsync(Api.P(Routes.TeamLead, pid, ("team", "default")), new SetTeamLeadRequest("tl"), TeamJson.Options);

        Assert.Equal("tl", (await res.ReadAsync<TeamDto>()).Lead);
        var missing = await human.PutAsJsonAsync(Api.P(Routes.TeamLead, pid, ("team", "default")), new SetTeamLeadRequest("ghost"), TeamJson.Options);
        await HttpAssert.ErrorAsync(missing, 404, ErrorCodes.AgentNotFound);
        var noTeam = await human.PutAsJsonAsync(Api.P(Routes.TeamLead, pid, ("team", "mobile")), new SetTeamLeadRequest("tl"), TeamJson.Options);
        await HttpAssert.ErrorAsync(noTeam, 404, ErrorCodes.TeamNotFound);
    }

    [Fact]
    public async Task Only_human_or_a_lead_can_set_a_team_lead()
    {
        await using var app = await TestApp.StartAsync();
        var pid = (await app.InitProjectAsync()).Project.Id;
        var (dev, _) = await app.JoinAsync(pid, "dev-1");

        var res = await dev.PutAsJsonAsync(Api.P(Routes.TeamLead, pid, ("team", "default")), new SetTeamLeadRequest("dev-1"), TeamJson.Options);

        await HttpAssert.ErrorAsync(res, 401, ErrorCodes.Unauthorized);
    }

    [Fact]
    public async Task Open_waits_end_with_server_unreachable_when_the_server_stops()
    {
        var app = await TestApp.StartAsync();
        var pid = (await app.InitProjectAsync()).Project.Id;
        var (tester, _) = await app.JoinAsync(pid, "tester", role: "tester");

        var wait = tester.GetAsync(Api.P(Routes.InboxWait, pid) + "?timeoutSeconds=60");
        await Task.Delay(100);
        var sw = Stopwatch.StartNew();
        app.App.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();

        var res = await wait.WaitAsync(TimeSpan.FromSeconds(15));
        // Ended by the shutdown, not by its 60 s timeout (T-20: 10 s separates the two on a slow CI runner).
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"the open wait ended {sw.Elapsed} after the stop (timeout 60 s)");
        await HttpAssert.ErrorAsync(res, 503, ErrorCodes.ServerUnreachable);
        await app.DisposeAsync();
    }
}
