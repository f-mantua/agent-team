using System.Net.Http.Json;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests;

/// <summary>
/// HOTFIX-005 (T-13): inside an agent session (TEAM_AGENT or AGENT_TEAM_RUNNER set) `--as` can only name that agent,
/// and the human token is never used to resume an agent: no `team --as human answer` past permit, no re-join as another.
/// </summary>
public class AgentSessionGuardTests
{
    static async Task<CliHarness> StartAsync()
    {
        var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("dev-1");
        await h.JoinAsync("tester");
        return h;
    }

    [Theory]
    [InlineData("human")]
    [InlineData("tester")]
    [InlineData("nobody")]
    public async Task Another_identity_after_as_is_refused_inside_an_agent_session(string other)
    {
        await using var h = await StartAsync();
        h.Variables["TEAM_AGENT"] = "dev-1";

        var res = await h.RunAsync("--as", other, "inbox");

        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ValidationError), res.ExitCode);
        Assert.Contains("refused inside an agent session: you are dev-1", res.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_session_s_own_name_and_no_as_both_act_as_the_agent()
    {
        await using var h = await StartAsync();
        Assert.Equal(0, (await h.RunAsync("--as", "tester", "send", "dev-1", "hello")).ExitCode);
        h.Variables["TEAM_AGENT"] = "dev-1";

        var own = await h.RunAsync("--as", "DEV-1", "--json", "inbox");
        var plain = await h.RunAsync("--json", "inbox");

        Assert.True(own.ExitCode == 0, own.Error);
        Assert.True(plain.ExitCode == 0, plain.Error);
        Assert.Contains(own.Json<List<MessageDto>>(), m => m.Body == "hello");
    }

    /// <summary>Tester's bug on T-13; architect: TEAM_AGENT rewritten to a reserved name (human, all, lead) is refused.</summary>
    [Theory]
    [InlineData("human", true)]
    [InlineData("Human", false)]
    [InlineData("all", false)]
    [InlineData("lead", true)]
    public async Task TEAM_AGENT_set_to_a_reserved_name_is_refused(string reserved, bool inRunner)
    {
        await using var h = await StartAsync();
        h.Variables["TEAM_AGENT"] = reserved;
        if (inRunner)
        {
            h.Variables["AGENT_TEAM_RUNNER"] = "1";
        }

        var asIt = await h.RunAsync("--as", reserved, "inbox");
        var plain = await h.RunAsync("inbox");

        Assert.All([asIt, plain], r =>
        {
            Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ValidationError), r.ExitCode);
            Assert.Contains($"refused inside an agent session: {reserved.ToLowerInvariant()} is a reserved name, not an agent", r.Error, StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("\t")]
    public async Task A_blank_TEAM_AGENT_is_a_session_for_every_check(string blank)
    {
        // PR #15 review 6: one helper decides 'in an agent session'; a blank TEAM_AGENT is not 'no session'.
        await using var h = await StartAsync();
        h.Variables["TEAM_AGENT"] = blank;

        var asHuman = await h.RunAsync("--as", "human", "inbox");
        var plain = await h.RunAsync("inbox");

        Assert.All([asHuman, plain], r =>
        {
            Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ValidationError), r.ExitCode);
            Assert.Contains("refused inside an agent session: TEAM_AGENT is set but blank", r.Error, StringComparison.Ordinal);
        });
        Assert.True(AgentTeam.Cli.Config.Identity.InAgentSession(h.Environment()));
    }

    [Fact]
    public async Task Inside_a_runner_without_TEAM_AGENT_every_identity_is_refused()
    {
        await using var h = await StartAsync();
        h.Variables["AGENT_TEAM_RUNNER"] = "1";

        var asHuman = await h.RunAsync("--as", "human", "inbox");
        var plain = await h.RunAsync("inbox");

        Assert.All([asHuman, plain], r =>
        {
            Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ValidationError), r.ExitCode);
            Assert.Contains("refused inside an agent session", r.Error, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task Outside_agent_sessions_as_is_free()
    {
        await using var h = await StartAsync();

        var res = await h.RunAsync("--as", "tester", "inbox");

        Assert.True(res.ExitCode == 0, res.Error);
    }

    [Fact]
    public async Task Inside_an_agent_session_the_human_token_never_resumes_an_agent()
    {
        await using var h = await CliHarness.StartAsync();
        var projectId = await h.SetupProjectAsync();
        using (var http = new HttpClient(h.Handler, disposeHandler: false) { BaseAddress = new Uri("http://localhost/") })
        {
            var join = await http.PostAsJsonAsync(Routes.Join.Replace("{projectId}", projectId, StringComparison.Ordinal),
                new JoinRequest { Name = "dev-be", Role = "dev", CliKind = CliKind.Claude }, TeamJson.Options);
            join.EnsureSuccessStatusCode();
        }
        h.Variables["TEAM_AGENT"] = "dev-be";

        var res = await h.RunAsync("--as", "dev-be", "inbox");

        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.Unauthorized), res.ExitCode);
        Assert.Null(new Config.CredentialStore(h.Dirs.DataDir).Get(projectId, "dev-be"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_repeated_option_is_a_validation_error_not_a_crash(bool inSession)
    {
        // Architect (HOTFIX-005 b): a parse error must never be an unhandled exception.
        await using var h = await StartAsync();
        if (inSession)
            h.Variables["TEAM_AGENT"] = "dev-1";

        var res = await h.RunAsync("--as", "dev-1", "--as", "human", "inbox");

        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ValidationError), res.ExitCode);
        Assert.Contains("validation_error", res.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("tester")]
    [InlineData("human")]
    [InlineData("newbie")]
    public async Task Inside_an_agent_session_join_with_another_name_is_refused(string other)
    {
        // Architect (HOTFIX-005 c): like --as.
        await using var h = await StartAsync();
        h.Variables["TEAM_AGENT"] = "dev-1";

        var res = await h.RunAsync("join", other, "--role", "dev");

        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ValidationError), res.ExitCode);
        Assert.Contains("refused inside an agent session: you are dev-1", res.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Inside_an_agent_session_join_with_its_own_name_works()
    {
        await using var h = await StartAsync();
        h.Variables["TEAM_AGENT"] = "dev-1";

        var res = await h.RunAsync("join", "dev-1", "--role", "dev");

        Assert.True(res.ExitCode == 0, res.Error);
    }

    [Theory]
    [InlineData("serve")]
    [InlineData("init")]
    [InlineData("board", "--web", "--no-open")]
    [InlineData("attach", "tester")]
    [InlineData("attach", "dev-1")]
    [InlineData("runners")]
    [InlineData("logs", "tester")]
    public async Task Human_only_commands_are_refused_inside_an_agent_session(params string[] args)
    {
        // Architect (HOTFIX-005 6): the server, a new project, board links, another session, the team's runners.
        await using var h = await StartAsync();
        h.Variables["TEAM_AGENT"] = "dev-1";

        var res = await h.RunAsync(args);

        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ValidationError), res.ExitCode);
        Assert.Contains($"`team {args[0]}", res.Error, StringComparison.Ordinal);
        Assert.Contains("refused inside an agent session", res.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Its_own_logs_and_the_plain_board_stay_allowed()
    {
        await using var h = await StartAsync();
        h.Variables["TEAM_AGENT"] = "dev-1";

        var logs = await h.RunAsync("logs", "dev-1");
        var board = await h.RunAsync("board");

        Assert.DoesNotContain("refused inside an agent session", logs.Error, StringComparison.Ordinal);
        Assert.True(board.ExitCode == 0, board.Error);
    }

    [Fact]
    public async Task Inside_an_agent_session_contract_publish_reads_only_files_in_the_working_folder()
    {
        // Architect (HOTFIX-005 7): publishing ~/.agent-team/credentials.json would hand human's token to every agent.
        await using var h = await StartAsync();
        h.Variables["TEAM_AGENT"] = "dev-1";
        var inside = Path.Combine(h.Dirs.Project, "api.md");
        File.WriteAllText(inside, "# api");
        var credentials = Path.Combine(h.Dirs.DataDir, "credentials.json");
        var link = Path.Combine(h.Dirs.Project, "innocent.md");
        File.CreateSymbolicLink(link, credentials);

        var ok = await h.RunAsync("contract", "publish", "api", "api.md");
        var outside = await h.RunAsync("contract", "publish", "creds", credentials);
        var viaLink = await h.RunAsync("contract", "publish", "creds", "innocent.md");
        var viaDots = await h.RunAsync("contract", "publish", "creds", Path.Combine("..", "home", ".agent-team", "credentials.json"));

        Assert.True(ok.ExitCode == 0, ok.Error);
        Assert.All([outside, viaLink, viaDots], r =>
        {
            Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ValidationError), r.ExitCode);
            // All three lead to credentials.json: the data folder is refused first (PR #15 review 3).
            Assert.Contains("never reads files in the Agent Team data folder", r.Error, StringComparison.Ordinal);
        });
        h.Variables.Remove("TEAM_AGENT");
        Assert.DoesNotContain("creds", (await h.RunAsync("contract", "list")).Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Outside_a_runner_the_working_folder_is_the_project_root_and_the_data_directory_is_always_refused()
    {
        // PR #15 review 3: the scope followed a cd (cd ~/.agent-team && team contract publish c credentials.json).
        await using var h = await StartAsync();
        h.Variables["TEAM_AGENT"] = "dev-1";
        File.WriteAllText(Path.Combine(h.Dirs.Project, "api.md"), "# api");
        var sub = Directory.CreateDirectory(Path.Combine(h.Dirs.Project, "docs")).FullName;

        var fromSub = await h.RunInAsync(sub, "contract", "publish", "api", Path.Combine("..", "api.md"));
        var inDataDir = await h.RunInAsync(h.Dirs.DataDir, "contract", "publish", "creds", "credentials.json");

        Assert.True(fromSub.ExitCode == 0, fromSub.Error);
        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ValidationError), inDataDir.ExitCode);
        Assert.Contains("never reads files in the Agent Team data folder", inDataDir.Error, StringComparison.Ordinal);
        h.Variables.Remove("TEAM_AGENT");
        Assert.DoesNotContain("creds", (await h.RunAsync("contract", "list")).Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Outside_a_runner_publish_needs_a_project_folder_and_it_must_be_the_command_s_project()
    {
        // T-16 (PR #15 second pass): no fallback to the current folder, and a cd into another project does not count.
        await using var h = await StartAsync();
        var pid = AgentTeam.Cli.Config.ProjectConfig.Find(h.Dirs.Project)!.Value.Config.ProjectId;
        h.Variables["TEAM_AGENT"] = "dev-1";
        var nowhere = h.Dirs.NewDir("nowhere");
        File.WriteAllText(Path.Combine(nowhere, "x.md"), "# x");
        var other = h.Dirs.NewDir("other-project");
        new AgentTeam.Cli.Config.ProjectConfig { ProjectId = "01OTHER0000000000000000000", Name = "other", Server = "http://127.0.0.1:1" }.Save(other);
        File.WriteAllText(Path.Combine(other, "y.md"), "# y");

        var noProject = await h.RunInAsync(nowhere, "--project", pid, "contract", "publish", "x", "x.md");
        var otherProject = await h.RunInAsync(other, "--project", pid, "contract", "publish", "y", "y.md");

        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ValidationError), noProject.ExitCode);
        Assert.Contains("no project folder (.team/config.json) above", noProject.Error, StringComparison.Ordinal);
        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ValidationError), otherProject.ExitCode);
        Assert.Contains("belongs to another project", otherProject.Error, StringComparison.Ordinal);
        h.Variables.Remove("TEAM_AGENT");
        Assert.NotEqual(0, (await h.RunAsync("contract", "show", "x")).ExitCode);
    }

    [Fact]
    public async Task Under_a_runner_the_data_directory_is_refused_even_inside_the_workdir()
    {
        // A workdir above the data folder (e.g. the home folder) still never reaches credentials.json.
        await using var h = await StartAsync();
        var work = Path.GetDirectoryName(h.Dirs.DataDir)!;
        var files = AgentTeam.Cli.Runner.RunnerFiles.At(h.Dirs.NewDir("runner-dev-1"));
        files.WriteAgent(new AgentTeam.Cli.Runner.RunnerAgent("p", "http://127.0.0.1:5199",
            new AgentTeam.Cli.Runner.AgentSpec { Name = "dev-1", Role = "dev", Cli = "claude", Workdir = work }));
        h.Variables["TEAM_AGENT"] = "dev-1";
        h.Variables["AGENT_TEAM_RUNNER"] = "1";
        h.Variables["AGENT_TEAM_RUNNER_DIR"] = files.Directory;

        var res = await h.RunAsync("contract", "publish", "creds", Path.Combine(h.Dirs.DataDir, "credentials.json"));

        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ValidationError), res.ExitCode);
        Assert.Contains("never reads files in the Agent Team data folder", res.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Under_a_runner_the_working_folder_is_the_agent_s_workdir()
    {
        await using var h = await StartAsync();
        var work = h.Dirs.NewDir("dev-1-worktree");
        File.WriteAllText(Path.Combine(work, "api.md"), "# api");
        File.WriteAllText(Path.Combine(h.Dirs.Project, "other.md"), "# other");
        var files = AgentTeam.Cli.Runner.RunnerFiles.At(h.Dirs.NewDir("runner-dev-1"));
        files.WriteAgent(new AgentTeam.Cli.Runner.RunnerAgent("p", "http://127.0.0.1:5199",
            new AgentTeam.Cli.Runner.AgentSpec { Name = "dev-1", Role = "dev", Cli = "claude", Workdir = work }));
        h.Variables["TEAM_AGENT"] = "dev-1";
        h.Variables["AGENT_TEAM_RUNNER"] = "1";
        h.Variables["AGENT_TEAM_RUNNER_DIR"] = files.Directory;

        var inWorkdir = await h.RunAsync("contract", "publish", "api", Path.Combine(work, "api.md"));
        var inProject = await h.RunAsync("contract", "publish", "other", "other.md");

        Assert.True(inWorkdir.ExitCode == 0, inWorkdir.Error);
        Assert.Contains("only files inside your working folder", inProject.Error, StringComparison.Ordinal);
    }
}
