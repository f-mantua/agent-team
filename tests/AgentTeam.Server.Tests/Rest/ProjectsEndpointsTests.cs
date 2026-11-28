using System.Net.Http.Json;
using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests.Rest;

public class ProjectsEndpointsTests
{
    [Fact]
    public async Task Post_projects_creates_project_and_returns_human_token()
    {
        await using var app = await TestApp.StartAsync();

        var res = await app.Client.PostAsJsonAsync(Routes.Projects,
            new InitProjectRequest { Name = "shop", RootPath = "/tmp/shop" }, TeamJson.Options);

        Assert.Equal(201, (int)res.StatusCode);
        var body = (await res.Content.ReadFromJsonAsync<InitProjectResponse>(TeamJson.Options))!;
        Assert.Equal("shop", body.Project.Name);
        Assert.False(string.IsNullOrEmpty(body.HumanToken));
        Assert.EndsWith("/" + body.Project.Id, res.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Invalid_project_name_is_a_validation_error()
    {
        await using var app = await TestApp.StartAsync();

        var res = await app.Client.PostAsJsonAsync(Routes.Projects, new InitProjectRequest { Name = "X" }, TeamJson.Options);

        await HttpAssert.ErrorAsync(res, 400, ErrorCodes.ValidationError);
    }

    [Fact]
    public async Task Get_projects_lists_all_and_get_by_id_requires_token()
    {
        await using var app = await TestApp.StartAsync();
        var a = await app.InitProjectAsync("alpha");
        await app.InitProjectAsync("beta");

        var list = await app.Client.GetFromJsonAsync<List<ProjectDto>>(Routes.Projects, TeamJson.Options);
        Assert.Equal(2, list!.Count);

        var one = await app.ClientWithToken(a.HumanToken)
            .GetFromJsonAsync<ProjectDto>(Routes.Fill(Routes.Project, ("projectId", a.Project.Id)), TeamJson.Options);
        Assert.Equal("alpha", one!.Name);

        var anon = await app.Client.GetAsync(Routes.Fill(Routes.Project, ("projectId", a.Project.Id)));
        await HttpAssert.ErrorAsync(anon, 401, ErrorCodes.Unauthorized);
    }

    [Fact]
    public async Task Unknown_project_id_is_not_found()
    {
        await using var app = await TestApp.StartAsync();
        var a = await app.InitProjectAsync("alpha");

        var res = await app.ClientWithToken(a.HumanToken)
            .GetAsync(Routes.Fill(Routes.Project, ("projectId", "01JDQ000000000000000000000")));

        await HttpAssert.ErrorAsync(res, 404, ErrorCodes.ProjectNotFound);
    }
}
