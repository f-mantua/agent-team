using System.Text.Json.Nodes;
using AgentTeam.Cli.Commands;
using AgentTeam.Cli.Config;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests;

public class ConfigTests
{
    [Fact]
    public void Find_walks_up_from_subdirectory_like_git()
    {
        using var dirs = new TempDirs();
        var config = new ProjectConfig { ProjectId = "01PID", Name = "shop", Server = "http://127.0.0.1:5199" };
        config.Save(dirs.Project);
        var nested = Directory.CreateDirectory(Path.Combine(dirs.Project, "src", "deep")).FullName;

        var found = ProjectConfig.Find(nested);

        Assert.NotNull(found);
        Assert.Equal(dirs.Project, found.Value.Root);
        Assert.Equal("01PID", found.Value.Config.ProjectId);
        Assert.Null(ProjectConfig.Find(dirs.Home));
    }

    [Fact]
    public void Config_file_has_the_documented_format()
    {
        using var dirs = new TempDirs();
        new ProjectConfig { ProjectId = "01PID", Name = "shop", Server = "http://127.0.0.1:5199" }.Save(dirs.Project);

        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(dirs.Project, ".team", "config.json")))!.AsObject();

        Assert.Equal("01PID", (string?)json["projectId"]);
        Assert.Equal("shop", (string?)json["name"]);
        Assert.Equal("http://127.0.0.1:5199", (string?)json["server"]);
        Assert.Equal("local", (string?)json["board"]!["provider"]);
        Assert.Equal(Protocol.Version, (string?)json["protocolVersion"]);
    }

    [Fact]
    public void Credentials_are_saved_per_project_and_agent_with_mode_600()
    {
        using var dirs = new TempDirs();
        var store = new CredentialStore(dirs.DataDir);

        store.Save("p1", "human", "t-human");
        store.Save("p1", "dev-1", "t-dev");
        store.Save("p2", "dev-1", "t-other");
        store.Save("p1", "dev-1", "t-dev-2");

        var reloaded = new CredentialStore(dirs.DataDir);
        Assert.Equal("t-human", reloaded.Get("p1", "human"));
        Assert.Equal("t-dev-2", reloaded.Get("p1", "dev-1"));
        Assert.Equal("t-other", reloaded.Get("p2", "dev-1"));
        Assert.Null(reloaded.Get("p2", "human"));
        Assert.Null(reloaded.Get("p3", "human"));

        var path = Path.Combine(dirs.DataDir, "credentials.json");
        var json = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Equal("t-human", (string?)json["p1"]!["human"]);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }
    }

    [Fact]
    public void Identity_uses_as_option_then_TEAM_AGENT_then_human()
    {
        using var dirs = new TempDirs();
        var env = Cli.Offline(dirs);
        var withVar = env with { Variables = new Dictionary<string, string?> { ["TEAM_AGENT"] = "tester" } };

        Assert.Equal("human", Identity.Resolve(null, env));
        Assert.Equal("tester", Identity.Resolve(null, withVar));
        Assert.Equal("dev-1", Identity.Resolve("dev-1", withVar));
    }

    [Fact]
    public void Data_directory_respects_AGENT_TEAM_HOME()
    {
        using var dirs = new TempDirs();
        var env = Cli.Offline(dirs);
        var custom = Path.Combine(dirs.Root, "custom");

        Assert.Equal(Path.Combine(dirs.Home, ".agent-team"), env.DataDirectory);
        Assert.Equal(custom, (env with { Variables = new Dictionary<string, string?> { ["AGENT_TEAM_HOME"] = custom } }).DataDirectory);
    }

    [Fact]
    public async Task Version_prints_the_tool_version()
    {
        using var dirs = new TempDirs();

        var res = await Cli.RunAsync(Cli.Offline(dirs), ["--version"]);

        Assert.Equal(0, res.ExitCode);
        Assert.Equal(BuildInfo.Version, res.Out.Trim());
        Assert.DoesNotContain("+", res.Out);
    }

    [Fact]
    public async Task Help_names_the_program_team_whatever_the_executable_name()
    {
        // The installed executable is called `team`, like the `team team create` subcommand:
        // the root command must not take its name from the executable (parser collision).
        using var dirs = new TempDirs();

        var root = await Cli.RunAsync(Cli.Offline(dirs), ["--help"]);
        var sub = await Cli.RunAsync(Cli.Offline(dirs), ["team", "create", "--help"]);

        Assert.Equal(0, root.ExitCode);
        Assert.Contains("  team [command] [options]", root.Out);
        Assert.Contains("  team team create <name> [options]", sub.Out);
        Assert.NotEqual("team", CliApp.BuildRoot(Cli.Offline(dirs)).Name);
    }

    [Fact]
    public async Task Outside_a_project_errors_with_project_not_found_and_suggests_init()
    {
        using var dirs = new TempDirs();

        var human = await Cli.RunAsync(Cli.Offline(dirs), ["members"]);
        var json = await Cli.RunAsync(Cli.Offline(dirs), ["members", "--json"]);

        Assert.Equal(4, human.ExitCode);
        Assert.StartsWith("error[project_not_found]: ", human.Error);
        Assert.Contains("team init", human.Error);
        Assert.Equal(4, json.ExitCode);
        Assert.Equal("project_not_found", (string?)JsonNode.Parse(json.Out)!["code"]);
    }

    [Fact]
    public async Task Project_comes_from_option_then_AGENT_TEAM_PROJECT_then_config()
    {
        // A worktree beside the repository has no .team/config.json: the runner passes the project in the environment.
        await using var h = await CliHarness.StartAsync();
        await h.InitAsync("shop");
        var shop = ProjectConfig.Find(h.Dirs.Project)!.Value.Config.ProjectId;
        var appRoot = h.Dirs.NewDir("app");
        Assert.Equal(0, (await h.RunInAsync(appRoot, "init", "--name", "app")).ExitCode);
        var app = ProjectConfig.Find(appRoot)!.Value.Config.ProjectId;
        var worktree = h.Dirs.NewDir("shop-be");

        h.Variables[CliEnvironment.ProjectVariable] = shop;
        var fromEnv = (await h.RunInAsync(worktree, "status", "--json")).Json<StatusResult>();
        var envOverConfig = (await h.RunInAsync(appRoot, "status", "--json")).Json<StatusResult>();
        var optionOverEnv = (await h.RunInAsync(worktree, "--project", "app", "status", "--json")).Json<StatusResult>();
        h.Variables[CliEnvironment.ProjectVariable] = "";
        var blankIgnored = (await h.RunInAsync(appRoot, "status", "--json")).Json<StatusResult>();
        h.Variables[CliEnvironment.ProjectVariable] = "nope";
        var unknown = await h.RunInAsync(worktree, "status");

        Assert.Equal(shop, fromEnv.Project.Id);
        Assert.Equal(shop, envOverConfig.Project.Id);
        Assert.Equal(app, optionOverEnv.Project.Id);
        Assert.Equal(app, blankIgnored.Project.Id);
        Assert.Equal(4, unknown.ExitCode);
        Assert.StartsWith("error[project_not_found]", unknown.Error);
    }

    [Fact]
    public async Task Server_comes_from_option_then_AGENT_TEAM_SERVER_then_config_then_default()
    {
        await using var h = await CliHarness.StartAsync();
        new ProjectConfig { ProjectId = "01PID", Name = "shop", Server = "http://config.test:5199" }.Save(h.Dirs.Project);
        var outside = h.Dirs.NewDir("outside");

        var fromConfig = await h.RunAsync("health");
        var fromDefault = await h.RunInAsync(outside, "health");
        h.Variables[CliEnvironment.ServerVariable] = "http://env.test:6000";
        var envOverConfig = await h.RunAsync("health");
        var optionOverEnv = await h.RunAsync("--server", "http://option.test:7000", "health");
        h.Variables[CliEnvironment.ServerVariable] = " ";
        var blankIgnored = await h.RunAsync("health");

        Assert.EndsWith("· http://config.test:5199", fromConfig.Out.Trim());
        Assert.EndsWith("· http://127.0.0.1:5199", fromDefault.Out.Trim());
        Assert.EndsWith("· http://env.test:6000", envOverConfig.Out.Trim());
        Assert.EndsWith("· http://option.test:7000", optionOverEnv.Out.Trim());
        Assert.EndsWith("· http://config.test:5199", blankIgnored.Out.Trim());
    }

    [Fact]
    public async Task Parse_errors_are_validation_errors()
    {
        using var dirs = new TempDirs();

        var res = await Cli.RunAsync(Cli.Offline(dirs), ["send"]);

        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ValidationError), res.ExitCode);
        Assert.StartsWith("error[validation_error]: ", res.Error);
    }
}
