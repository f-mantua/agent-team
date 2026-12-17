using System.Collections.Concurrent;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Runner;
using AgentTeam.FakeCli;

namespace AgentTeam.Cli.Tests.CommandsUpsert;

/// <summary>
/// 006 T009: `team init`, `team up` and `team restart` record the project in projects.json (contracts/known-projects.md),
/// before any runner starts; a failing write is a warning line, never a failed command.
/// </summary>
public sealed class KnownProjectsUpsertTests : IAsyncLifetime
{
    const string OneAgent = """{"version":1,"agents":[{"name":"be-dev","role":"dev","cli":"claude"}]}""";

    CliHarness h = null!;
    readonly FakeCliPath fake = FakeCliPath.Create();
    readonly RecordingHost host = new();

    public async ValueTask InitializeAsync()
    {
        h = await CliHarness.StartAsync();
        h.Variables["PATH"] = fake.Directory;
        host.ProjectsFile = Path.Combine(h.Dirs.DataDir, KnownProjects.FileName);
    }

    public async ValueTask DisposeAsync()
    {
        fake.Dispose();
        await h.DisposeAsync();
    }

    /// <summary>Records detached starts and whether projects.json already existed at that moment.</summary>
    sealed class RecordingHost : IProcessHost
    {
        public string ProjectsFile { get; set; } = "";
        public ConcurrentQueue<bool> ProjectsFileExistedAtStart { get; } = new();

        public Task<ProcessResult> RunAsync(CliInvocation invocation, Action<string> onStdout, Action<string> onStderr, CancellationToken ct) =>
            Task.FromResult(new ProcessResult(0, false));

        public Task<int> RunInteractiveAsync(CliInvocation invocation, CancellationToken ct) => throw new NotSupportedException();

        public int StartDetached(CliInvocation invocation)
        {
            ProjectsFileExistedAtStart.Enqueue(File.Exists(ProjectsFile));
            return 4242;
        }
    }

    CliEnvironment Env() => h.Environment() with
    {
        Processes = host,
        TeamExecutable = "/opt/team/team",
        StopWait = TimeSpan.FromMilliseconds(500),
        PollInterval = TimeSpan.FromMilliseconds(10),
        MaxWaitPerCall = TimeSpan.FromSeconds(1),
    };

    Task<CliResult> Run(params string[] args) => Cli.RunAsync(Env(), args);

    KnownProjects Known() => new(h.Dirs.DataDir);

    async Task<string> RunnerProjectAsync()
    {
        var projectId = await h.SetupProjectAsync();
        File.WriteAllText(AgentsFile.PathIn(h.Dirs.Project), OneAgent);
        return projectId;
    }

    /// <summary>Makes projects.json unwritable: a folder where the file should be.</summary>
    void BreakProjectsFile() => Directory.CreateDirectory(Path.Combine(h.Dirs.DataDir, KnownProjects.FileName));

    [Fact]
    public async Task Init_records_the_project_with_its_folder_and_server()
    {
        await h.InitAsync();

        var config = ProjectConfig.Find(h.Dirs.Project)!.Value.Config;
        var entry = Assert.Single(Known().List());
        Assert.Equal(config.ProjectId, entry.ProjectId);
        Assert.Equal("shop", entry.Name);
        Assert.Equal(WiderPermissions.RealPath(h.Dirs.Project), entry.Folder);
        Assert.Equal(config.Server, entry.Server);
    }

    [Fact]
    public async Task Init_in_an_already_initialized_folder_records_it_too()
    {
        var projectId = await h.SetupProjectAsync();

        var res = await h.RunAsync("init");

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Equal(projectId, Assert.Single(Known().List()).ProjectId);
    }

    [Fact]
    public async Task Up_records_the_project_before_starting_runners()
    {
        var projectId = await RunnerProjectAsync();

        var res = await Run("up");

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Equal([true], host.ProjectsFileExistedAtStart);
        Assert.Equal(projectId, Assert.Single(Known().List()).ProjectId);
    }

    [Fact]
    public async Task Restart_records_the_project_before_starting_the_runner()
    {
        var projectId = await RunnerProjectAsync();

        var res = await Run("restart", "be-dev");

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Equal([true], host.ProjectsFileExistedAtStart);
        Assert.Equal(projectId, Assert.Single(Known().List()).ProjectId);
    }

    [Fact]
    public async Task A_failing_write_is_a_warning_line_and_init_still_succeeds()
    {
        BreakProjectsFile();

        var res = await h.RunAsync("init", "--name", "shop", "--json");

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.True(File.Exists(ProjectConfig.PathIn(h.Dirs.Project)));
        var warning = Assert.Single(res.Error.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.StartsWith("warning: could not record the project in ", warning, StringComparison.Ordinal);
        Assert.Contains(KnownProjects.FileName, warning, StringComparison.Ordinal);
        Assert.StartsWith("{", res.Out.TrimStart(), StringComparison.Ordinal); // --json stdout stays clean
    }

    [Fact]
    public async Task A_failing_write_is_a_warning_line_and_up_and_restart_still_start_runners()
    {
        await RunnerProjectAsync();
        BreakProjectsFile();

        var up = await Run("up");
        var restart = await Run("restart", "be-dev");

        Assert.True(up.ExitCode == 0, up.Error);
        Assert.True(restart.ExitCode == 0, restart.Error);
        Assert.Contains("warning: could not record the project in ", up.Error, StringComparison.Ordinal);
        Assert.Contains("warning: could not record the project in ", restart.Error, StringComparison.Ordinal);
        Assert.Equal(2, host.ProjectsFileExistedAtStart.Count);
    }
}
