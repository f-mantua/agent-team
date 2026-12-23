using System.Net.Http.Json;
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
        Assert.Equal(401, (int)(await board.DeleteAsync(url)).StatusCode);
        (await human.DeleteAsync(url)).EnsureSuccessStatusCode();
        Assert.DoesNotContain("clear_claude_limit", McpToolNames.All);
    }

    [Fact]
    public async Task Policy_changes_require_human_current_revision_and_reject_inline_overrides()
    {
        await using var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();
        var pid = init.Project.Id;
        using var human = app.ClientWithToken(init.HumanToken);
        var (agent, _) = await app.JoinAsync(pid, "dev");
        var url = Api.P(Routes.Project,pid) + "/agents/dev";
        var policy = new UsagePolicy(0,new(100));
        Assert.Equal(403, (int)(await agent.PutAsJsonAsync(url + "/usage-policy", policy)).StatusCode);
        var saved = await (await human.PutAsJsonAsync(url + "/usage-policy", policy)).ReadAsync<UsagePolicy>();
        Assert.Equal(1, saved.Revision);
        Assert.False((await human.PutAsJsonAsync(url + "/usage-policy", policy)).IsSuccessStatusCode);
        Assert.Equal(saved, await (await human.GetAsync(url + "/usage-policy")).ReadAsync<UsagePolicy>());
        var start = url + "/attempts/" + Ulid.NewUlid() + "/start";
        Assert.False((await agent.PostJsonAsync(start, new { provider="claude",policyRevision=1,limits=new {} })).IsSuccessStatusCode);
        Assert.False((await agent.PostJsonAsync(start, new AttemptStart("claude","s",true))).IsSuccessStatusCode);
    }
}
