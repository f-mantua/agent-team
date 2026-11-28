using System.Net.Http.Json;
using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests.Rest;

public class AuthTests
{
    [Fact]
    public async Task Valid_token_identifies_the_agent()
    {
        await using var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();
        var client = app.ClientWithToken(init.HumanToken);

        var me = await client.GetFromJsonAsync<AgentDto>(Routes.Fill(Routes.Me, ("projectId", init.Project.Id)), TeamJson.Options);

        Assert.Equal("human", me!.Name);
        Assert.Equal("human", me.Address);
    }

    [Fact]
    public async Task Missing_token_is_unauthorized()
    {
        await using var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();

        var res = await app.Client.GetAsync(Routes.Fill(Routes.Me, ("projectId", init.Project.Id)));

        await HttpAssert.ErrorAsync(res, 401, ErrorCodes.Unauthorized);
    }

    [Fact]
    public async Task Unknown_token_is_unauthorized()
    {
        await using var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();

        var res = await app.ClientWithToken("nope").GetAsync(Routes.Fill(Routes.Me, ("projectId", init.Project.Id)));

        await HttpAssert.ErrorAsync(res, 401, ErrorCodes.Unauthorized);
    }

    [Fact]
    public async Task Token_of_another_project_is_forbidden()
    {
        await using var app = await TestApp.StartAsync();
        var a = await app.InitProjectAsync("alpha");
        var b = await app.InitProjectAsync("beta");

        var res = await app.ClientWithToken(a.HumanToken).GetAsync(Routes.Fill(Routes.Me, ("projectId", b.Project.Id)));

        await HttpAssert.ErrorAsync(res, 403, ErrorCodes.ForbiddenProject);
    }
}
