using AgentTeam.Server.Tests.Mcp;
using System.Text.Json;
using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests;

public class UsageContractTests
{
    [Fact]
    public void Quiet_info_round_trips()
    {
        const string json = """{"to":["a"],"type":"info","body":"FYI","noWake":true}""";
        var value = JsonSerializer.Deserialize<SendMessageRequest>(json, TeamJson.Options);
        Assert.Contains("\"noWake\":true", JsonSerializer.Serialize(value, TeamJson.Options));
    }

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.Parse("2026-12-19T00:01:00Z");
    }

    [Fact]
    public async Task Midnight_replay_baseline_and_access()
    {
        var clock = new Clock();
        await using var app = await TestApp.StartAsync(time: clock);
        var init = await app.InitProjectAsync();
        var pid = init.Project.Id;
        var (agent, _) = await app.JoinAsync(pid, "dev");
        using var human = app.ClientWithToken(init.HumanToken);
        var route = Api.P(Routes.Usage, pid);
        for (int i = 0; i < 10; i++)
        {
            var url = Api.P(Routes.Project, pid) + "/agents/dev/attempts/01MA75EA43B44CPTHXJNGH6PM" + i;
            var start = new AttemptStart("claude", "s", false);
            var finish = new AttemptFinish(clock.GetUtcNow().AddMinutes(i == 0 ? -2 : 0), "completed", "s",
                new UsageTokens(1, 2, 0, 3, 6), 7, 100 + i);
            Assert.Equal(403, (int)(await human.PostJsonAsync(url + "/start", start)).StatusCode);
            (await agent.PostJsonAsync(url + "/start", start)).EnsureSuccessStatusCode();
            (await agent.PostJsonAsync(url + "/finish", finish)).EnsureSuccessStatusCode();
            (await agent.PostJsonAsync(url + "/finish", finish)).EnsureSuccessStatusCode();
            Assert.False((await agent.PostJsonAsync(url + "/finish", finish with { State = "failed" })).IsSuccessStatusCode);
        }
        var snapshot = await (await human.GetAsync(route)).ReadAsync<UsageSnapshot>();
        Assert.Equal(9, snapshot.Project!.TurnsToday);
        Assert.Equal(10, snapshot.Project.TurnsLastHour);
        Assert.Equal(9m, snapshot.Project.EstimatedUsd);
        Assert.Equal(54, snapshot.Project.Tokens.Total);
        Assert.Null((await (await agent.GetAsync(route)).ReadAsync<UsageSnapshot>()).Project);
        await using var mcp = await app.ConnectMcpAsync(pid);
        await mcp.JoinMcpAsync("other");
        var self = (await mcp.CallAsync(McpToolNames.GetUsage)).Ok<UsageSnapshot>();
        Assert.Null(self.Project);
        Assert.DoesNotContain("dev", self.Agents.Keys);
    }

    [Fact]
    public async Task Manual_clearance_requires_human_session()
    {
        await using var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();
        var pid = init.Project.Id;
        using var human = app.ClientWithToken(init.HumanToken);
        var (agent, _) = await app.JoinAsync(pid, "dev");
        var url = Api.P(Routes.Usage, pid) + "/claude-limit";
        var access = await (await human.PostJsonAsync(Api.P(Routes.BoardAccess, pid), new BoardAccessRequest())).ReadAsync<BoardAccessDto>();
        using var board = app.ClientWithToken(access.Token);
        Assert.Equal(403, (int)(await agent.DeleteAsync(url)).StatusCode);
        Assert.Equal(403, (int)(await board.DeleteAsync(url)).StatusCode);
        (await human.DeleteAsync(url)).EnsureSuccessStatusCode();
        Assert.DoesNotContain("clear_claude_limit", McpToolNames.All);
    }
}
