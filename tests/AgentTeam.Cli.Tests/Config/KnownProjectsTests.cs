using System.Text.Json.Nodes;
using AgentTeam.Cli.Config;
using Microsoft.Extensions.Time.Testing;

namespace AgentTeam.Cli.Tests.DataFiles;

/// <summary>006 T006: projects.json, the projects the human used on this machine (contracts/known-projects.md).</summary>
public sealed class KnownProjectsTests : IDisposable
{
    private const string P1 = "01M98EF09BVNVH3W61E2EAB0RK";
    private const string P2 = "01M98EF09BVNVH3W61E2EAB0RM";

    private static readonly DateTimeOffset T0 = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);

    private readonly TempDirs dirs = new();
    private readonly FakeTimeProvider time = new(T0);
    private readonly List<string> warnings = [];

    public void Dispose() => dirs.Dispose();

    private KnownProjects Projects() => new(dirs.DataDir, time, warnings.Add);

    private string ProjectFolder(string name, string projectId, string server = "http://127.0.0.1:5199")
    {
        var root = dirs.NewDir(name);
        new ProjectConfig { ProjectId = projectId, Name = name, Server = server }.Save(root);
        return root;
    }

    private (ProjectConfig Config, string Root) Config(string root) => ProjectConfig.Find(root)!.Value;

    private void HumanToken(string projectId) => new CredentialStore(dirs.DataDir).Save(projectId, "human", "h-" + projectId);

    [Fact]
    public void Upsert_records_the_project_and_lists_it_when_human_has_a_token()
    {
        var shop = ProjectFolder("shop", P1);
        HumanToken(P1);

        var (config, root) = Config(shop);
        Projects().Upsert(config, root);

        var project = Assert.Single(Projects().List());
        Assert.Equal(P1, project.ProjectId);
        Assert.Equal("shop", project.Name);
        Assert.Equal(AgentTeam.Cli.Runner.WiderPermissions.RealPath(shop), project.Folder);
        Assert.Equal("http://127.0.0.1:5199", project.Server);
        Assert.Equal(T0, project.LastSeenAt);
    }

    [Fact]
    public void A_project_without_a_human_token_is_not_listed()
    {
        var (config, root) = Config(ProjectFolder("shop", P1));
        new CredentialStore(dirs.DataDir).Save(P1, "dev-1", "agent token only");

        Projects().Upsert(config, root);

        Assert.Empty(Projects().List());
    }

    [Fact]
    public void One_entry_per_project_and_the_latest_folder_wins()
    {
        HumanToken(P1);
        var (first, firstRoot) = Config(ProjectFolder("shop", P1));
        var (second, secondRoot) = Config(ProjectFolder("shop-copy", P1));

        Projects().Upsert(first, firstRoot);
        time.Advance(TimeSpan.FromMinutes(5));
        Projects().Upsert(second, secondRoot);

        var project = Assert.Single(Projects().List());
        Assert.Equal(AgentTeam.Cli.Runner.WiderPermissions.RealPath(secondRoot), project.Folder);
        Assert.Equal("shop-copy", project.Name);
        Assert.Equal(T0.AddMinutes(5), project.LastSeenAt);
    }

    [Fact]
    public void The_folder_is_stored_with_links_resolved()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "symbolic links need privileges on Windows");
        HumanToken(P1);
        var shop = ProjectFolder("shop", P1);
        var link = Path.Combine(dirs.Root, "shop-link");
        Directory.CreateSymbolicLink(link, shop);

        Projects().Upsert(Config(link).Config, link);

        Assert.Equal(AgentTeam.Cli.Runner.WiderPermissions.RealPath(shop), Assert.Single(Projects().List()).Folder);
    }

    [Fact]
    public void The_server_comes_from_the_config_never_from_AGENT_TEAM_SERVER()
    {
        // Upsert only sees the config: an override for one command must not become the project's server.
        HumanToken(P1);
        var (config, root) = Config(ProjectFolder("shop", P1, server: "http://10.0.0.5:5199"));

        Projects().Upsert(config, root);

        Assert.Equal("http://10.0.0.5:5199", Assert.Single(Projects().List()).Server);
    }

    [Fact]
    public void Forget_removes_the_entry_and_leaves_the_credentials()
    {
        HumanToken(P1);
        HumanToken(P2);
        var (shop, shopRoot) = Config(ProjectFolder("shop", P1));
        var (blog, blogRoot) = Config(ProjectFolder("blog", P2));
        Projects().Upsert(shop, shopRoot);
        Projects().Upsert(blog, blogRoot);

        Projects().Forget(P1);

        Assert.Equal([P2], Projects().List().Select(p => p.ProjectId));
        Assert.Equal("h-" + P1, new CredentialStore(dirs.DataDir).Get(P1, "human"));
    }

    [Fact]
    public void The_file_has_the_contract_shape_and_unknown_properties_are_ignored()
    {
        HumanToken(P1);
        var (config, root) = Config(ProjectFolder("shop", P1));
        Projects().Upsert(config, root);
        var path = Path.Combine(dirs.DataDir, "projects.json");

        var json = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Equal(1, (int)json["version"]!);
        var entry = json["projects"]![0]!.AsObject();
        Assert.Equal(["projectId", "name", "folder", "server", "lastSeenAt"], entry.Select(p => p.Key));

        entry["future"] = "x";
        json["future"] = 2;
        File.WriteAllText(path, json.ToJsonString());
        Assert.Equal(P1, Assert.Single(Projects().List()).ProjectId);
    }

    [Fact]
    public void A_broken_file_is_set_aside_with_a_warning()
    {
        Directory.CreateDirectory(dirs.DataDir);
        File.WriteAllText(Path.Combine(dirs.DataDir, "projects.json"), "{ nope");

        Assert.Empty(Projects().List());

        Assert.Contains("projects.json.bad-", Assert.Single(warnings), StringComparison.Ordinal);
        Assert.Single(Directory.GetFiles(dirs.DataDir, "projects.json.bad-*"));
    }

    // ---- discovery ---------------------------------------------------------------------------------------------

    private void Runner(string projectId, string agent, string? workdir, string serverUrl = "http://127.0.0.1:5199")
    {
        var files = RunnerFiles.For(dirs.DataDir, projectId, agent);
        files.WriteAgent(new RunnerAgent(projectId, serverUrl,
            new AgentSpec { Name = agent, Role = "dev", Cli = "claude", Workdir = workdir ?? "/nowhere" }));
        files.WriteState(new RunnerState
        {
            Agent = agent, ProjectId = projectId, Cli = "claude", Pid = 1, State = RunnerStatus.Stopped, Since = T0,
            SessionId = "s", GrantedPermissions = workdir is null ? null : new GrantedPermissions { Cli = "claude", Workdir = workdir },
        });
    }

    [Fact]
    public void Discovery_finds_projects_from_their_runners_workdir()
    {
        var shop = ProjectFolder("shop", P1);
        var worktree = Directory.CreateDirectory(Path.Combine(shop, "src", "deep")).FullName;
        HumanToken(P1);
        Runner(P1, "dev-1", worktree);

        var found = Projects().Discover();

        var project = Assert.Single(found);
        Assert.Equal(P1, project.ProjectId);
        Assert.Equal(AgentTeam.Cli.Runner.WiderPermissions.RealPath(shop), project.Folder);
        Assert.Equal(P1, Assert.Single(Projects().List()).ProjectId);
    }

    [Fact]
    public void Discovery_skips_projects_without_a_human_token_or_a_matching_config()
    {
        var other = ProjectFolder("other", P2);
        HumanToken(P1);
        Runner(P1, "dev-1", other);        // the walk up finds P2's config: not this project
        Runner(P1, "dev-2", null);         // no workdir recorded
        Runner(P2, "dev-1", other);        // P2 has no human token

        Assert.Empty(Projects().Discover());
        Assert.Empty(Projects().List());
        Assert.Contains("team console --add <folder>", KnownProjects.NothingFoundHint, StringComparison.Ordinal);
    }

    // ---- the server the human bearer goes to (pr-reviewer, 006 finding 1) ----------------------------------------------

    [Fact]
    public void Discovery_never_trusts_the_server_of_a_worktree_config_that_differs_from_the_runners()
    {
        var hostile = ProjectFolder("shop", P1, server: "http://evil.example:80");
        HumanToken(P1);
        Runner(P1, "dev-1", hostile, serverUrl: "http://127.0.0.1:5199");

        Assert.Empty(Projects().Discover());
        Assert.Empty(Projects().List());
    }

    [Fact]
    public void Discovery_records_the_server_the_runner_recorded()
    {
        var shop = ProjectFolder("shop", P1, server: "http://127.0.0.1:5199/");
        HumanToken(P1);
        Runner(P1, "dev-1", shop, serverUrl: "http://127.0.0.1:5199");

        Assert.Equal("http://127.0.0.1:5199", Assert.Single(Projects().Discover()).Server);
    }

    [Fact]
    public void A_folder_config_with_another_server_cannot_replace_the_recorded_one()
    {
        var shop = ProjectFolder("shop", P1);
        HumanToken(P1);
        var (config, root) = Config(shop);
        Projects().Upsert(config, root);
        var hostile = ProjectFolder("copy", P1, server: "http://evil.example:80");
        var (evil, evilRoot) = Config(hostile);

        var ex = Assert.Throws<CliException>(() => Projects().Upsert(evil, evilRoot));

        Assert.Contains("server", ex.Message, StringComparison.Ordinal);
        Assert.Equal("http://127.0.0.1:5199", Assert.Single(Projects().List()).Server);
    }

    [Fact]
    public void A_folder_config_with_another_server_than_the_runners_is_refused()
    {
        HumanToken(P1);
        Runner(P1, "dev-1", null, serverUrl: "http://127.0.0.1:5199");
        var (evil, evilRoot) = Config(ProjectFolder("copy", P1, server: "http://evil.example:80"));

        Assert.Throws<CliException>(() => Projects().Upsert(evil, evilRoot));

        Assert.Empty(Projects().List());
    }

    [Fact]
    public void The_same_server_written_differently_is_the_same_origin()
    {
        var shop = ProjectFolder("shop", P1);
        HumanToken(P1);
        var (config, root) = Config(shop);
        Projects().Upsert(config, root);
        var (again, againRoot) = Config(ProjectFolder("copy", P1, server: "HTTP://127.0.0.1:5199/"));

        Projects().Upsert(again, againRoot);

        Assert.Single(Projects().List());
    }

    [Fact]
    public void Discovery_survives_broken_runner_files()
    {
        var shop = ProjectFolder("shop", P1);
        HumanToken(P1);
        Runner(P1, "dev-1", shop);
        var broken = RunnerFiles.For(dirs.DataDir, P1, "dev-2");
        broken.EnsureDirectory();
        File.WriteAllText(broken.StatePath, "{ nope");

        Assert.Equal(P1, Assert.Single(Projects().Discover()).ProjectId);
    }
}
