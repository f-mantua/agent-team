using AgentTeam.Cli.Commands;
using AgentTeam.Cli.Config;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests;

public class ProjectCommandsTests
{
    [Fact]
    public async Task Init_with_name_and_local_board()
    {
        await using var h = await CliHarness.StartAsync();

        var res = await h.RunAsync("init", "--name", "app", "--board", "local", "--json");

        Assert.Equal(BoardProvider.Local, res.Json<ProjectDto>().Board.Provider);
        Assert.Equal(BoardProvider.Local, ProjectConfig.Find(h.Dirs.Project)!.Value.Config.Board.Provider);
    }

    [Fact]
    public async Task Init_rejects_an_unknown_board()
    {
        await using var h = await CliHarness.StartAsync();

        var res = await h.RunAsync("init", "--name", "app", "--board", "trello");

        Assert.Equal(2, res.ExitCode);
        Assert.False(File.Exists(Path.Combine(h.Dirs.Project, ".team", "config.json")));
    }

    [Fact]
    public async Task Init_name_conflict_shows_the_server_suggestion()
    {
        await using var h = await CliHarness.StartAsync();
        await h.InitAsync("shop");
        var other = h.Dirs.NewDir("p2");

        var res = await h.RunInAsync(other, "init", "--name", "shop");

        Assert.Equal(5, res.ExitCode);
        Assert.StartsWith("error[project_name_conflict]", res.Error);
        Assert.Contains("team init --name shop-2", res.Error);
        Assert.False(File.Exists(Path.Combine(other, ".team", "config.json")));
    }

    [Fact]
    public async Task Projects_lists_the_instance_projects()
    {
        await using var h = await CliHarness.StartAsync();
        await h.InitAsync("shop");
        await h.RunInAsync(h.Dirs.NewDir("p2"), "init", "--name", "app");

        var human = await h.RunInAsync(h.Dirs.Home, "projects");
        var json = (await h.RunInAsync(h.Dirs.Home, "projects", "--json")).Json<List<ProjectDto>>();

        Assert.Equal(0, human.ExitCode);
        Assert.Equal(["app", "shop"], json.Select(p => p.Name).Order());
        Assert.All(json, p => Assert.Contains(p.Id, human.Out));
    }

    [Fact]
    public async Task Status_shows_server_project_teams_and_members()
    {
        await using var h = await CliHarness.StartAsync();
        await h.InitAsync("shop");
        await h.JoinAsync("dev-1");
        await h.RunAsync("--as", "dev-1", "busy");

        var human = await h.RunAsync("status");
        var json = (await h.RunAsync("status", "--json")).Json<StatusResult>();

        Assert.Equal(0, human.ExitCode);
        Assert.Contains("shop", human.Out);
        Assert.Contains("default", human.Out);
        Assert.Contains("dev-1@default", human.Out);
        Assert.Contains("busy", human.Out);
        Assert.Equal("ok", json.Health.Status);
        Assert.Equal("shop", json.Project.Name);
        Assert.Contains(json.Teams, t => t.Name == "default" && t.Members.Any(m => m.Name == "dev-1"));
    }

    [Fact]
    public async Task Project_option_overrides_detection_by_name_or_id()
    {
        await using var h = await CliHarness.StartAsync();
        await h.InitAsync("shop");
        var pid = ProjectConfig.Find(h.Dirs.Project)!.Value.Config.ProjectId;
        var outside = h.Dirs.NewDir("elsewhere");

        var byName = (await h.RunInAsync(outside, "--project", "shop", "status", "--json")).Json<StatusResult>();
        var byId = (await h.RunInAsync(outside, "--project", pid, "status", "--json")).Json<StatusResult>();
        var unknown = await h.RunInAsync(outside, "--project", "nope", "status");

        Assert.Equal(pid, byName.Project.Id);
        Assert.Equal(pid, byId.Project.Id);
        Assert.Equal(4, unknown.ExitCode);
        Assert.StartsWith("error[project_not_found]", unknown.Error);
    }

    [Fact]
    public async Task Outside_a_project_fails_with_project_not_found()
    {
        await using var h = await CliHarness.StartAsync();

        var res = await h.RunInAsync(h.Dirs.NewDir("empty"), "status");

        Assert.Equal(4, res.ExitCode);
        Assert.Contains("team init", res.Error);
    }

    [Fact]
    public async Task From_a_subfolder_the_nearest_project_is_used()
    {
        await using var h = await CliHarness.StartAsync();
        await h.InitAsync("shop");
        var p2 = h.Dirs.NewDir("p2");
        await h.RunInAsync(p2, "init", "--name", "app");
        var nested = Directory.CreateDirectory(Path.Combine(p2, "src", "deep")).FullName;

        var status = (await h.RunInAsync(nested, "status", "--json")).Json<StatusResult>();

        Assert.Equal("app", status.Project.Name);
        Assert.Equal(ProjectConfig.Find(p2)!.Value.Config.ProjectId, status.Project.Id);
    }
}
