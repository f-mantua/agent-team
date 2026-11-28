using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests.Rest;

/// <summary>POST/DELETE board/access (specs/002-web-board/contracts/rest-api.md, research.md R2).</summary>
public class BoardAccessEndpointTests
{
    [Fact]
    public async Task Human_gets_a_board_token_and_a_link_carrying_it_in_the_fragment()
    {
        await using var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();
        var pid = init.Project.Id;
        var human = app.ClientWithToken(init.HumanToken);

        var res = await human.PostAsync(Api.P(Routes.BoardAccess, pid), null);

        Assert.Equal(201, (int)res.StatusCode);
        var access = await res.ReadAsync<BoardAccessDto>();
        Assert.False(string.IsNullOrWhiteSpace(access.Token));
        Assert.NotEqual(init.HumanToken, access.Token);
        Assert.Equal($"http://localhost/board/{pid}#token={access.Token}", access.Url);
        var me = await app.ClientWithToken(access.Token).GetAsync(Api.P(Routes.Me, pid));
        Assert.Equal("human", (await me.ReadAsync<AgentDto>()).Name);
    }

    [Fact]
    public async Task Each_request_gets_a_new_token()
    {
        await using var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();
        var human = app.ClientWithToken(init.HumanToken);

        var first = await (await human.PostAsync(Api.P(Routes.BoardAccess, init.Project.Id), null)).ReadAsync<BoardAccessDto>();
        var second = await (await human.PostAsync(Api.P(Routes.BoardAccess, init.Project.Id), null)).ReadAsync<BoardAccessDto>();

        Assert.NotEqual(first.Token, second.Token);
    }

    [Fact]
    public async Task Agents_cannot_create_or_revoke_board_access()
    {
        await using var app = await TestApp.StartAsync();
        var pid = (await app.InitProjectAsync()).Project.Id;
        var (lead, _) = await app.JoinAsync(pid, "tl", role: "lead");

        await HttpAssert.ErrorAsync(await lead.PostAsync(Api.P(Routes.BoardAccess, pid), null), 403, ErrorCodes.HumanOnly);
        await HttpAssert.ErrorAsync(await lead.DeleteAsync(Api.P(Routes.BoardAccess, pid)), 403, ErrorCodes.HumanOnly);
    }

    [Fact]
    public async Task Revoking_invalidates_every_board_token_but_not_the_human_session()
    {
        await using var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();
        var pid = init.Project.Id;
        var human = app.ClientWithToken(init.HumanToken);
        var a = await (await human.PostAsync(Api.P(Routes.BoardAccess, pid), null)).ReadAsync<BoardAccessDto>();
        var b = await (await human.PostAsync(Api.P(Routes.BoardAccess, pid), null)).ReadAsync<BoardAccessDto>();

        var res = await human.DeleteAsync(Api.P(Routes.BoardAccess, pid));

        Assert.Equal(204, (int)res.StatusCode);
        foreach (var token in new[] { a.Token, b.Token })
        {
            await HttpAssert.ErrorAsync(await app.ClientWithToken(token).GetAsync(Api.P(Routes.Me, pid)), 401, ErrorCodes.Unauthorized);
        }
        Assert.Equal("human", (await (await human.GetAsync(Api.P(Routes.Me, pid))).ReadAsync<AgentDto>()).Name);
    }

    [Fact]
    public async Task A_board_token_cannot_be_used_on_another_project()
    {
        await using var app = await TestApp.StartAsync();
        var shop = await app.InitProjectAsync("shop");
        var blog = await app.InitProjectAsync("blog");
        var access = await (await app.ClientWithToken(shop.HumanToken).PostAsync(Api.P(Routes.BoardAccess, shop.Project.Id), null))
            .ReadAsync<BoardAccessDto>();

        var res = await app.ClientWithToken(access.Token).GetAsync(Api.P(Routes.Me, blog.Project.Id));

        await HttpAssert.ErrorAsync(res, 403, ErrorCodes.ForbiddenProject);
    }
}
