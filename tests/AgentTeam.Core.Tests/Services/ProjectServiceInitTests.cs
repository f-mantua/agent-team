using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Tests.Services;

public class ProjectServiceInitTests
{
    [Fact]
    public async Task Init_creates_project_default_team_and_human_with_token()
    {
        var h = new CoreHarness();

        var res = await h.InitProjectAsync("shop");

        Assert.Matches("^[0-9A-HJKMNP-TV-Z]{26}$", res.Project.Id);
        Assert.Equal("shop", res.Project.Name);
        Assert.Equal("/tmp/shop", res.Project.RootPath);
        Assert.Equal(BoardProvider.Local, res.Project.Board.Provider);
        Assert.False(string.IsNullOrEmpty(res.HumanToken));

        var teams = await h.Core.Teams.ListAsync(res.Project.Id);
        Assert.Equal("default", Assert.Single(teams).Name);

        var me = await h.Core.Agents.AuthenticateAsync(res.Project.Id, res.HumanToken);
        Assert.Equal("human", me.Name);
        Assert.Equal(Roles.Human, me.Role);
    }

    [Fact]
    public async Task Get_and_list_projects()
    {
        var h = new CoreHarness();
        var a = await h.InitProjectAsync("alpha");
        await h.InitProjectAsync("beta");

        Assert.Equal("alpha", (await h.Core.Projects.GetAsync(a.Project.Id)).Name);
        Assert.Equal(["alpha", "beta"], (await h.Core.Projects.ListAsync()).Select(p => p.Name).Order());
    }

    [Fact]
    public async Task Unknown_project_is_not_found()
    {
        var h = new CoreHarness();
        var ex = await Assert.ThrowsAsync<TeamException>(() => h.Core.Projects.GetAsync("01JDQ000000000000000000000"));
        Assert.Equal(ErrorCodes.ProjectNotFound, ex.Code);
    }

    [Fact]
    public async Task Invalid_name_is_rejected()
    {
        var h = new CoreHarness();
        var ex = await Assert.ThrowsAsync<TeamException>(() => h.InitProjectAsync("Shop!"));
        Assert.Equal(ErrorCodes.ValidationError, ex.Code);
    }
}
