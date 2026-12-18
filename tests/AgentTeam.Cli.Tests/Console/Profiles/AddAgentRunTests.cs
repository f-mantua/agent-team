using System.Text.Json.Nodes;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console;
using AgentTeam.Cli.Console.Profiles;
using AgentTeam.Cli.Runner;

namespace AgentTeam.Cli.Tests.Console.Profiles;

/// <summary>006 T046: the steps of adding an agent, with a fake git, fake `team` commands and a fake runner (data-model.md "Add agent").</summary>
public sealed class AddAgentRunTests : IDisposable
{
    static readonly DateTimeOffset T0 = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);

    readonly TempDirs dirs = new();
    readonly FakeHost host = new();
    readonly KnownProject project;
    readonly string agentsPath;
    readonly List<string> progress = [];

    public AddAgentRunTests()
    {
        project = new KnownProject("p1", "shop", dirs.Project, "http://s", T0);
        Directory.CreateDirectory(Path.Combine(dirs.Project, ".team"));
        agentsPath = AgentsFile.PathIn(dirs.Project);
        File.WriteAllText(agentsPath, """{"version":1,"defaults":{"maxTurnsPerHour":5},"agents":[{"name":"be-dev","role":"dev","cli":"claude"}]}""");
        File.WriteAllText(Path.Combine(dirs.Project, "TEAM.md"), "team rules");
        File.WriteAllText(Path.Combine(dirs.Project, ".mcp.json"), "{}");
    }

    public void Dispose() => dirs.Dispose();

    sealed class FakeHost : IAddAgentHost
    {
        public List<string> Calls { get; } = [];
        public int WorktreeCode { get; set; }
        public int BranchExistsCode { get; set; } = 1;
        public bool UpOk { get; set; } = true;
        public bool SendOk { get; set; } = true;
        public bool Waiting { get; set; } = true;
        public string? AgentsAtUp { get; private set; }
        public string? AgentsPath { get; set; }

        public Task<(int Code, string Output)> GitAsync(string folder, IReadOnlyList<string> args, CancellationToken ct)
        {
            Calls.Add("git " + string.Join(' ', args));
            if (args[0] == "rev-parse")
            {
                return Task.FromResult((BranchExistsCode, ""));
            }
            if (args[0] == "worktree" && WorktreeCode == 0)
            {
                Directory.CreateDirectory(args[2]);
            }
            return Task.FromResult((WorktreeCode, WorktreeCode == 0 ? "" : "fatal: not a git repository"));
        }

        public Task<PaletteResult> TeamAsync(KnownProject project, IReadOnlyList<string> args, CancellationToken ct)
        {
            Calls.Add("team " + string.Join(' ', args));
            if (args[0] == "up")
            {
                AgentsAtUp = File.ReadAllText(AgentsPath!);
                return Task.FromResult(UpOk ? new PaletteResult(0, "started") : new PaletteResult(1, "cannot start"));
            }
            return Task.FromResult(SendOk ? new PaletteResult(0, "sent") : new PaletteResult(1, "server down"));
        }

        public Task<bool> WaitWaitingAsync(KnownProject project, string agent, TimeSpan limit, CancellationToken ct)
        {
            Calls.Add($"wait {agent} {limit.TotalSeconds:0}");
            return Task.FromResult(Waiting);
        }
    }

    AgentProfile Profile(string permissions = "edits") => new()
    {
        Name = "dev",
        Role = "dev",
        Permissions = permissions,
        Allow = ["Bash(dotnet test:*)"],
        StartingPrompt = "Join the team.",
    };

    string NewFolder(string name = "shop-dev-2") => Path.Combine(dirs.Root, name);

    AddAgentRequest Request(string name = "dev-2", string? folder = null, AgentProfile? profile = null) =>
        new(project, profile ?? Profile(), name, folder ?? NewFolder());

    Task<AddAgentReport> RunAsync(AddAgentRequest request)
    {
        host.AgentsPath = agentsPath;
        return new AddAgentRun(host).RunAsync(request, progress.Add, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task All_steps_run_in_order_and_the_result_is_a_working_team()
    {
        var report = await RunAsync(Request());

        Assert.True(report.Ok, report.Failure);
        Assert.Equal(Enum.GetValues<AddAgentStep>().Where(s => s != AddAgentStep.Validated).Prepend(AddAgentStep.Validated), report.Done);
        Assert.Equal(
        [
            "git rev-parse --verify --quiet refs/heads/agent/dev-2",
            $"git worktree add {NewFolder()} -b agent/dev-2 HEAD",
            "team up dev-2 --accept-wider",
            "wait dev-2 30",
            "team send --type info -- dev-2 Join the team.",
        ], host.Calls);
        Assert.Contains("Added dev-2", report.Text("dev-2"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_agents_file_gets_the_entry_with_a_relative_workdir_and_keeps_the_rest()
    {
        await RunAsync(Request());

        var document = JsonNode.Parse(File.ReadAllText(agentsPath))!;
        Assert.Equal(5, (int)document["defaults"]!["maxTurnsPerHour"]!);
        var agents = document["agents"]!.AsArray();
        Assert.Equal(["be-dev", "dev-2"], agents.Select(a => (string)a!["name"]!));
        Assert.Equal("../shop-dev-2", (string)agents[1]!["workdir"]!);
        Assert.Equal("edits", (string)agents[1]!["permissions"]!);
        Assert.Equal("dev", (string)agents[1]!["role"]!);
        Assert.Equal(2, AgentsFile.Load(dirs.Project).Count);
        Assert.Contains("dev-2", host.AgentsAtUp, StringComparison.Ordinal); // written before the runner starts
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(agentsPath)!, "*.tmp"));
    }

    [Fact]
    public async Task Untracked_team_md_and_mcp_json_are_copied_but_a_file_the_worktree_has_is_kept()
    {
        host.Calls.Clear();
        Directory.CreateDirectory(NewFolder());
        // the folder must not exist: precreate it from the fake git instead
        Directory.Delete(NewFolder());
        var folder = NewFolder();
        var report = await RunAsync(Request(folder: folder));
        Assert.Equal("team rules", File.ReadAllText(Path.Combine(folder, "TEAM.md")));
        Assert.Equal("{}", File.ReadAllText(Path.Combine(folder, ".mcp.json")));
        Assert.True(report.Ok, report.Failure);

        File.WriteAllText(Path.Combine(dirs.Project, "TEAM.md"), "changed");
        var second = NewFolder("shop-dev-3");
        await RunAsync(Request("dev-3", second) with { }); // new copy gets the changed file
        Assert.Equal("changed", File.ReadAllText(Path.Combine(second, "TEAM.md")));
    }

    [Fact]
    public async Task A_used_name_a_bad_name_an_existing_folder_or_branch_are_refused_before_any_change()
    {
        var before = File.ReadAllText(agentsPath);
        Directory.CreateDirectory(NewFolder("taken"));

        var reports = new[]
        {
            await RunAsync(Request("be-dev")),
            await RunAsync(Request("Bad Name")),
            await RunAsync(Request("dev-9", NewFolder("taken"))),
            await RunAsync(Request(profile: Profile() with { StartingPrompt = "" })),
        };

        Assert.All(reports, r =>
        {
            Assert.False(r.Ok);
            Assert.Empty(r.Done);
        });
        Assert.Contains("already in .team/agents.json", reports[0].Failure, StringComparison.Ordinal);
        Assert.Contains("already exists", reports[2].Failure, StringComparison.Ordinal);
        Assert.DoesNotContain(host.Calls, c => c.StartsWith("git worktree", StringComparison.Ordinal) || c.StartsWith("team", StringComparison.Ordinal));
        Assert.Equal(before, File.ReadAllText(agentsPath));

        host.BranchExistsCode = 0;
        var branch = await RunAsync(Request());
        Assert.Contains("branch agent/dev-2 already exists", branch.Failure, StringComparison.Ordinal);
        Assert.DoesNotContain(host.Calls, c => c.StartsWith("git worktree", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_failed_worktree_stops_with_the_command_to_run_by_hand_and_changes_nothing_else()
    {
        host.WorktreeCode = 128;
        var before = File.ReadAllText(agentsPath);

        var report = await RunAsync(Request());

        Assert.False(report.Ok);
        Assert.Equal([AddAgentStep.Validated], report.Done);
        Assert.Contains("fatal: not a git repository", report.Failure, StringComparison.Ordinal);
        Assert.Equal([$"git worktree add {NewFolder()} -b agent/dev-2 HEAD"], report.ByHand);
        Assert.Equal(before, File.ReadAllText(agentsPath));
    }

    [Fact]
    public async Task A_runner_that_fails_to_start_leaves_the_worktree_and_a_whole_agents_file_and_says_how_to_finish()
    {
        host.UpOk = false;

        var report = await RunAsync(Request());

        Assert.False(report.Ok);
        Assert.Equal([AddAgentStep.Validated, AddAgentStep.WorktreeCreated, AddAgentStep.FilesCopied, AddAgentStep.AgentsFileWritten], report.Done);
        Assert.Contains("cannot start", report.Failure, StringComparison.Ordinal);
        Assert.Contains("team up dev-2", report.ByHand);
        Assert.True(Directory.Exists(NewFolder())); // never removed
        Assert.Equal(2, AgentsFile.Load(dirs.Project).Count);
        var text = report.Text("dev-2");
        Assert.Contains("Done: Validated, WorktreeCreated, FilesCopied, AgentsFileWritten", text, StringComparison.Ordinal);
        Assert.Contains("To finish by hand: team up dev-2", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_runner_that_does_not_reach_waiting_in_30_seconds_stops_before_the_prompt()
    {
        host.Waiting = false;

        var report = await RunAsync(Request());

        Assert.False(report.Ok);
        Assert.Equal(AddAgentStep.RunnerStarted, report.Done[^1]);
        Assert.Contains("did not reach waiting within 30 s", report.Failure, StringComparison.Ordinal);
        Assert.DoesNotContain(host.Calls, c => c.StartsWith("team send", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_prompt_that_cannot_be_sent_is_reported_with_everything_else_done()
    {
        host.SendOk = false;

        var report = await RunAsync(Request());

        Assert.False(report.Ok);
        Assert.Equal(AddAgentStep.Joined, report.Done[^1]);
        Assert.Contains("server down", report.Failure, StringComparison.Ordinal);
        Assert.Contains(report.ByHand, c => c.StartsWith("team send dev-2", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Progress_is_reported_as_the_steps_complete()
    {
        await RunAsync(Request());

        Assert.Contains(progress, p => p.StartsWith("Worktree ", StringComparison.Ordinal));
        Assert.Contains("agents.json updated.", progress);
    }
}
