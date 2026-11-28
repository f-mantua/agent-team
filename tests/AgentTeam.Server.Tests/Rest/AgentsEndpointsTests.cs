using System.Net.Http.Json;
using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests.Rest;

public class AgentsEndpointsTests
{
    [Fact]
    public async Task Join_returns_token_and_rejoin_resumes()
    {
        await using var app = await TestApp.StartAsync();
        var pid = (await app.InitProjectAsync()).Project.Id;

        var (_, first) = await app.JoinAsync(pid, "dev-1");
        var (_, second) = await app.JoinAsync(pid, "dev-1");

        Assert.False(first.Resumed);
        Assert.True(second.Resumed);
        Assert.Equal("dev-1@default", second.Agent.Address);
        Assert.Equal(CliKind.Claude, second.Agent.CliKind);
    }

    [Fact]
    public async Task Join_conflict_and_validation_errors()
    {
        await using var app = await TestApp.StartAsync();
        var pid = (await app.InitProjectAsync()).Project.Id;
        await app.JoinAsync(pid, "dev-1");

        var conflict = await app.Client.PostJsonAsync(Api.P(Routes.Join, pid), new JoinRequest { Name = "dev-1", Role = "tester" });
        await HttpAssert.ErrorAsync(conflict, 409, ErrorCodes.AgentNameConflict);
        var reserved = await app.Client.PostJsonAsync(Api.P(Routes.Join, pid), new JoinRequest { Name = "all", Role = "dev" });
        await HttpAssert.ErrorAsync(reserved, 400, ErrorCodes.ReservedName);
    }

    [Fact]
    public async Task List_me_status_and_leave()
    {
        await using var app = await TestApp.StartAsync();
        var pid = (await app.InitProjectAsync()).Project.Id;
        var (dev, _) = await app.JoinAsync(pid, "dev-1");

        var me = await dev.GetFromJsonAsync<AgentDto>(Api.P(Routes.Me, pid), TeamJson.Options);
        Assert.Equal("dev-1", me!.Name);

        var busy = await dev.PutAsJsonAsync(Api.P(Routes.MeStatus, pid), new SetStatusRequest(AgentStatus.Busy), TeamJson.Options);
        Assert.Equal(AgentStatus.Busy, (await busy.ReadAsync<AgentDto>()).Status);
        var bad = await dev.PutAsJsonAsync(Api.P(Routes.MeStatus, pid), new SetStatusRequest(AgentStatus.Offline), TeamJson.Options);
        await HttpAssert.ErrorAsync(bad, 400, ErrorCodes.ValidationError);

        var list = await dev.GetFromJsonAsync<List<AgentDto>>(Api.P(Routes.Agents, pid) + "?team=default", TeamJson.Options);
        Assert.Equal(["dev-1", "human"], list!.Select(a => a.Name));

        Assert.Equal(204, (int)(await dev.PostAsync(Api.P(Routes.MeLeave, pid), null)).StatusCode);
    }
}
