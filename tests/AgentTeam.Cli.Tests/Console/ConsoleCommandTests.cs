using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests.Console;

/// <summary>006 T008: `team console` guards, `--add`, and what it opens (contracts/cli.md); the UI itself is a fake here.</summary>
public sealed class ConsoleCommandTests : IAsyncLifetime
{
    CliHarness h = null!;
    readonly List<ConsoleStart> opened = [];

    public async ValueTask InitializeAsync() => h = await CliHarness.StartAsync();

    public async ValueTask DisposeAsync() => await h.DisposeAsync();

    CliEnvironment Env(string? cwd = null, bool input = true, bool output = true) => h.Environment(cwd) with
    {
        InputIsTerminal = input,
        OutputIsTerminal = output,
        RunConsole = (start, _) =>
        {
            opened.Add(start);
            return Task.FromResult(0);
        },
    };

    Task<CliResult> Run(params string[] args) => Cli.RunAsync(Env(), args);

    static void AssertValidationError(CliResult res, string text)
    {
        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ValidationError), res.ExitCode);
        var printed = res.Error + res.Out; // with --json the error is JSON on stdout
        Assert.Contains(ErrorCodes.ValidationError, printed, StringComparison.Ordinal);
        Assert.Contains(text, printed, StringComparison.Ordinal);
    }

    // ---- guards -------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("TEAM_AGENT", "be-dev")]
    [InlineData("AGENT_TEAM_RUNNER", "1")]
    public async Task Inside_an_agent_session_it_is_refused_like_team_up(string variable, string value)
    {
        h.Variables[variable] = value;

        var res = await Run("console");
        var up = await Run("up");

        AssertValidationError(res, "refused inside an agent session");
        Assert.Contains(variable, res.Error, StringComparison.Ordinal);
        Assert.Equal(up.Error.Replace("team up", "team console", StringComparison.Ordinal), res.Error);
        Assert.Empty(opened);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task Without_a_terminal_on_stdin_or_stdout_it_is_refused(bool input, bool output)
    {
        var res = await Cli.RunAsync(Env(input: input, output: output), ["console"]);

        AssertValidationError(res, "team console needs a terminal");
        Assert.Empty(opened);
    }

    [Theory]
    [InlineData("--json")]
    [InlineData("--as", "human")]
    [InlineData("--project", "shop")]
    [InlineData("--server", "http://127.0.0.1:5199")]
    public async Task Global_options_are_refused(params string[] option)
    {
        var res = await Run(["console", .. option]);

        AssertValidationError(res, $"{option[0]} is not available for ");
        Assert.Empty(opened);
    }

    // ---- --add --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Add_registers_the_project_of_a_folder_without_opening_the_console()
    {
        var projectId = await h.SetupProjectAsync();
        var sub = Directory.CreateDirectory(Path.Combine(h.Dirs.Project, "src", "web")).FullName;
        var elsewhere = h.Dirs.NewDir("elsewhere");

        // No terminal needed: --add never opens the UI.
        var res = await Cli.RunAsync(Env(elsewhere, input: false, output: false), ["console", "--add", sub]);

        Assert.True(res.ExitCode == 0, res.Error);
        var folder = WiderPermissions.RealPath(h.Dirs.Project);
        Assert.Equal($"Added project shop ({folder}).", res.Out.TrimEnd());
        var entry = Assert.Single(new KnownProjects(h.Dirs.DataDir).List());
        Assert.Equal((projectId, folder), (entry.ProjectId, entry.Folder));
        Assert.Empty(opened);
    }

    [Fact]
    public async Task Add_takes_a_folder_relative_to_the_current_one()
    {
        await h.SetupProjectAsync();

        var res = await Cli.RunAsync(Env(h.Dirs.Root), ["console", "--add", "shop"]);

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Single(new KnownProjects(h.Dirs.DataDir).List());
    }

    [Fact]
    public async Task Add_without_a_human_token_is_unauthorized()
    {
        new ProjectConfig { ProjectId = "01JZZZZZZZZZZZZZZZZZZZZZZZ", Name = "shop", Server = "http://127.0.0.1:5199" }.Save(h.Dirs.Project);

        var res = await Cli.RunAsync(Env(h.Dirs.Root), ["console", "--add", h.Dirs.Project]);

        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.Unauthorized), res.ExitCode);
        Assert.Contains($"error[{ErrorCodes.Unauthorized}]", res.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(new KnownProjects(h.Dirs.DataDir).FilePath));
    }

    [Fact]
    public async Task Add_of_a_folder_without_a_project_is_a_validation_error()
    {
        var empty = h.Dirs.NewDir("empty");

        var res = await Cli.RunAsync(Env(h.Dirs.Root), ["console", "--add", empty]);

        AssertValidationError(res, "No .team/config.json");
    }

    [Fact]
    public async Task Add_of_a_missing_folder_is_a_validation_error()
    {
        var res = await Cli.RunAsync(Env(h.Dirs.Root), ["console", "--add", Path.Combine(h.Dirs.Root, "missing")]);

        AssertValidationError(res, "not found");
    }

    // ---- opening ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Started_in_a_project_folder_it_records_the_project_and_opens_it()
    {
        var projectId = await h.SetupProjectAsync();

        var res = await Run("console");

        Assert.True(res.ExitCode == 0, res.Error);
        var start = Assert.Single(opened);
        Assert.Equal(new ConsoleView.Project(projectId, ProjectPane.Agents), start.Model.View);
        Assert.Equal(projectId, Assert.Single(start.Model.Projects).Known.ProjectId);
        Assert.Equal(projectId, Assert.Single(new KnownProjects(h.Dirs.DataDir).List()).ProjectId);
    }

    /// <summary>pr-reviewer, 006 finding 1: the first launch inside a project folder used to skip discovery altogether.</summary>
    [Fact]
    public async Task First_launch_inside_a_project_still_discovers_the_other_projects_of_the_runners()
    {
        var projectId = await h.SetupProjectAsync();
        const string other = "01JZZZZZZZZZZZZZZZZZZZZZZZ";
        var server = ProjectConfig.Find(h.Dirs.Project)!.Value.Config.Server;
        var folder = h.Dirs.NewDir("other");
        new ProjectConfig { ProjectId = other, Name = "other", Server = server }.Save(folder);
        new CredentialStore(h.Dirs.DataDir).Save(other, Identity.Human, "h-other");
        var runner = RunnerFiles.For(h.Dirs.DataDir, other, "dev-1");
        runner.WriteAgent(new RunnerAgent(other, server, new AgentSpec { Name = "dev-1", Role = "dev", Cli = "claude", Workdir = folder }));
        runner.WriteState(new RunnerState
        {
            Agent = "dev-1", ProjectId = other, Cli = "claude", Pid = 1, State = RunnerStatus.Stopped, Since = DateTimeOffset.UtcNow,
            SessionId = "s", GrantedPermissions = new GrantedPermissions { Cli = "claude", Workdir = folder },
        });
        Assert.False(new KnownProjects(h.Dirs.DataDir).Exists);

        var res = await Run("console");

        Assert.True(res.ExitCode == 0, res.Error);
        var start = Assert.Single(opened);
        Assert.Equal([other, projectId], start.Model.Projects.Select(p => p.Known.ProjectId).Order(StringComparer.Ordinal));
        Assert.Equal(new ConsoleView.Project(projectId, ProjectPane.Agents), start.Model.View);
    }

    [Fact]
    public async Task Started_elsewhere_it_opens_the_overview_of_the_known_projects()
    {
        var projectId = await h.SetupProjectAsync();
        new KnownProjects(h.Dirs.DataDir).Upsert(ProjectConfig.Find(h.Dirs.Project)!.Value.Config, h.Dirs.Project);

        var res = await Cli.RunAsync(Env(h.Dirs.NewDir("elsewhere")), ["console"]);

        Assert.True(res.ExitCode == 0, res.Error);
        var start = Assert.Single(opened);
        Assert.Equal(ConsoleView.Overview, start.Model.View);
        Assert.Equal(projectId, Assert.Single(start.Model.Projects).Known.ProjectId);
    }

    [Fact]
    public async Task Without_projects_json_it_discovers_projects_from_the_runner_folders()
    {
        var projectId = await h.SetupProjectAsync();
        var files = RunnerFiles.For(h.Dirs.DataDir, projectId, "be-dev");
        files.EnsureDirectory();
        // A runner records its server in agent.json (known-projects.md): discovery uses that one, never the folder's.
        files.WriteAgent(new RunnerAgent(projectId, ProjectConfig.Find(h.Dirs.Project)!.Value.Config.Server,
            new AgentSpec { Name = "be-dev", Role = "dev", Cli = "claude", Workdir = h.Dirs.Project }));
        files.WriteState(new RunnerState
        {
            Agent = "be-dev", ProjectId = projectId, Cli = "claude", Pid = 1, State = RunnerStatus.Stopped,
            Since = DateTimeOffset.UtcNow, SessionId = "5f0c2f4e-0000-4000-8000-000000000001", GrantedPermissions = new GrantedPermissions { Cli = "claude", Workdir = h.Dirs.Project },
        });

        var res = await Cli.RunAsync(Env(h.Dirs.NewDir("elsewhere")), ["console"]);

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Equal(projectId, Assert.Single(Assert.Single(opened).Model.Projects).Known.ProjectId);
    }

    [Fact]
    public async Task The_exit_code_is_the_consoles()
    {
        var res = await Cli.RunAsync(Env(h.Dirs.NewDir("elsewhere")) with { RunConsole = (_, _) => Task.FromResult(0) }, ["console"]);

        Assert.Equal(0, res.ExitCode);
        Assert.Equal("", res.Out);
    }

    [Fact]
    public async Task An_unhandled_error_of_the_console_is_printed_as_a_cli_error()
    {
        var env = Env(h.Dirs.NewDir("elsewhere")) with { RunConsole = (_, _) => throw new InvalidOperationException("boom") };

        var res = await Cli.RunAsync(env, ["console"]);

        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.InternalError), res.ExitCode);
        Assert.Contains($"error[{ErrorCodes.InternalError}]: team console failed: boom", res.Error, StringComparison.Ordinal);
    }
}
