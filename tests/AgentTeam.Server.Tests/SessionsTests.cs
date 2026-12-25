using System.Net;
using System.Net.Http.Json;
using AgentTeam.Contracts;
using AgentTeam.Server.Tests.Mcp;

namespace AgentTeam.Server.Tests;

public sealed class SessionsTests
{
    [Fact]
    public async Task Renewal_replaces_only_the_calling_session_and_revocation_invalidates_the_device()
    {
        await using var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();
        var pid = init.Project.Id;
        using var owner = app.ClientWithToken(init.HumanToken);
        var sessions = Api.P(NetworkRoutes.Sessions,pid);
        var access = await (await owner.PostJsonAsync(Api.P(Routes.BoardAccess,pid),new { answer = true })).ReadAsync<BoardAccessDto>();
        var list = await owner.GetFromJsonAsync<SessionDto[]>(sessions);
        Assert.Contains(list!, d => d.Id == access.SessionId && d.Scope == "board");
        var (agent,_) = await app.JoinAsync(pid,"alice");
        using var client = agent;
        var renewal = await (await client.PostJsonAsync(sessions + "/renew",new {})).ReadAsync<RenewalDto>();
        var me = Api.P(Routes.Me,pid);
        Assert.Equal(HttpStatusCode.Unauthorized,(await client.GetAsync(me)).StatusCode);
        using var fresh = app.ClientWithToken(renewal.Token);
        Assert.True((await fresh.GetAsync(me)).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.NoContent,(await owner.DeleteAsync(sessions + "/" + access.SessionId)).StatusCode);
        using var read = app.ClientWithToken(access.Token);
        Assert.False((await read.GetAsync(Api.P(Routes.BoardView,pid))).IsSuccessStatusCode);
        Assert.True((await fresh.GetAsync(me)).IsSuccessStatusCode);
        await using var mcp = await app.ConnectMcpAsync(pid);
        await mcp.JoinMcpAsync("bob");
        (await mcp.CallAsync("renew_session")).Ok<RenewalDto>();
        (await mcp.CallAsync(McpToolNames.WhoAmI)).Ok<AgentDto>();
    }

    [Fact] // T-36 A: by id, all board links at once, and an agent that leaves.
    public async Task Every_way_of_revoking_keeps_the_session_listed_with_revokedAt()
    {
        await using var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();
        var pid = init.Project.Id;
        using var owner = app.ClientWithToken(init.HumanToken);
        var sessions = Api.P(NetworkRoutes.Sessions,pid);
        async Task<BoardAccessDto> LinkAsync() =>
            await (await owner.PostJsonAsync(Api.P(Routes.BoardAccess,pid),new { answer = true, write = true })).ReadAsync<BoardAccessDto>();
        async Task<SessionDto[]> ListAsync() => (await owner.GetFromJsonAsync<SessionDto[]>(sessions,TeamJson.Options))!;
        var one = await LinkAsync();
        var two = await LinkAsync();
        var (agent,_) = await app.JoinAsync(pid,"alice");
        using var alice = agent;

        await owner.DeleteAsync(sessions + "/" + one.SessionId);
        var first = Assert.Single(await ListAsync(), s => s.Id == one.SessionId);
        Assert.NotNull(first.RevokedAt);
        Assert.Equal("board",first.Scope);
        Assert.All((await ListAsync()).Where(s => s.Id != one.SessionId), s => Assert.Null(s.RevokedAt));

        await owner.DeleteAsync(sessions + "/" + one.SessionId);
        await owner.DeleteAsync(Api.P(Routes.BoardAccess,pid));
        await alice.PostJsonAsync(Api.P(Routes.MeLeave,pid),new { });

        var list = await ListAsync();
        Assert.Equal(first.RevokedAt, Assert.Single(list, s => s.Id == one.SessionId).RevokedAt);
        Assert.NotNull(Assert.Single(list, s => s.Id == two.SessionId).RevokedAt);
        Assert.NotNull(Assert.Single(list, s => s.Agent == "alice").RevokedAt);
        Assert.Null(Assert.Single(list, s => s.Scope == "human").RevokedAt);
        foreach (var token in new[] { one.Token, one.AnswerToken!, one.WriteToken!, two.Token })
        {
            using var dead = app.ClientWithToken(token);
            Assert.Equal(HttpStatusCode.Unauthorized,(await dead.GetAsync(Api.P(Routes.BoardView,pid))).StatusCode);
        }
    }

    [Fact]
    public async Task Third_wait_is_throttled_and_revocation_ends_both_open_waits()
    {
        await using var app = await TestApp.StartAsync();
        var p = await app.InitProjectAsync();
        using var human = app.ClientWithToken(p.HumanToken);
        var sessions = Api.P(NetworkRoutes.Sessions,p.Project.Id);
        var (agent,_) = await app.JoinAsync(p.Project.Id,"alice");
        using var client = agent;
        var list = await human.GetFromJsonAsync<SessionDto[]>(sessions);
        var id = Assert.Single(list!, x => x.Agent == "alice").Id;
        var path = Api.P(Routes.InboxWait,p.Project.Id) + "?timeoutSeconds=10";
        var waits = new[] {client.GetAsync(path),client.GetAsync(path),client.GetAsync(path)};
        var excess = await await Task.WhenAny(waits).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(HttpStatusCode.TooManyRequests, excess.StatusCode);
        Assert.NotNull(excess.Headers.RetryAfter);
        await human.DeleteAsync(sessions + "/" + id);
        var results = await Task.WhenAll(waits).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.All(results, w => Assert.False(w.IsSuccessStatusCode));
    }
}
