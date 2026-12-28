using System.Text.Json.Nodes;
using AgentTeam.Cli.Client;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests;

/// <summary>010 (T021): `team permission list|approve|deny|escalate|block`.</summary>
public class PermissionCommandTests
{
    const string Server = "http://127.0.0.1:5199";
    const string Action = "tool \"bash\", input command=\"make all\", in \"/work\"";

    static async Task<(CliHarness H, string ProjectId)> StartAsync()
    {
        var h = await CliHarness.StartAsync();
        var pid = await h.SetupProjectAsync();
        await h.JoinAsync("be-dev");
        await h.JoinAsync("tl", "lead");
        Assert.Equal(0, (await h.RunAsync("--as", "tl", "busy")).ExitCode);
        return (h, pid);
    }

    static async Task<PermissionDto> AskAsync(CliHarness h, string pid, PermissionRoute route = PermissionRoute.Lead, string? category = null,
        string request = Action)
    {
        using var api = TeamApiClient.Create(h.Environment(), Server, new CredentialStore(h.Dirs.DataDir).Get(pid, "be-dev"));
        return await api.CreatePermissionAsync(pid, new CreatePermissionRequest
        {
            Tool = "bash", Request = request, Route = route, Reason = "not covered by a rule", Category = category, UndoSeconds = 60,
        }, CancellationToken.None);
    }

    static Task<CliResult> Run(CliHarness h, string agent, params string[] args) => h.RunAsync(["--as", agent, "permission", .. args]);

    [Fact]
    public async Task List_shows_the_whole_request_and_who_it_waits_for()
    {
        var (h, pid) = await StartAsync();
        await using var _ = h;
        Assert.Contains("No open permission requests.", (await Run(h, "tl", "list")).Out);
        var lead = await AskAsync(h, pid);
        var human = await AskAsync(h, pid, PermissionRoute.Human, "push", "tool \"bash\", input command=\"git push\", in \"/work\"");

        var res = await Run(h, "human", "list");

        Assert.Equal(0, res.ExitCode);
        Assert.Contains($"{lead.Id}  be-dev@default  lead", res.Out);
        Assert.Contains($"{human.Id}  be-dev@default  human", res.Out);
        Assert.Contains(Action, res.Out);
        Assert.Contains("git push", res.Out);
        Assert.Contains("push", res.Out);
        Assert.Contains("not covered by a rule", res.Out);
    }

    [Fact]
    public async Task List_leaves_out_the_closed_ones_unless_all_are_asked_for()
    {
        var (h, pid) = await StartAsync();
        await using var _ = h;
        var p = await AskAsync(h, pid);
        Assert.Equal(0, (await Run(h, "tl", "deny", p.Id, "--reason", "use the script")).ExitCode);

        Assert.DoesNotContain(p.Id, (await Run(h, "tl", "list")).Out);
        var all = await Run(h, "tl", "list", "--all");
        Assert.Contains($"{p.Id}  be-dev@default  denied", all.Out);
        Assert.Contains("use the script", all.Out);

        var json = JsonNode.Parse((await Run(h, "tl", "list", "--all", "--json")).Out)!.AsArray();
        Assert.Equal((p.Id, "denied"), ((string?)Assert.Single(json)!["id"], (string?)json[0]!["state"]));
    }

    [Fact]
    public async Task A_lead_approves_and_the_human_blocks_in_the_undo_window()
    {
        var (h, pid) = await StartAsync();
        await using var _ = h;
        var p = await AskAsync(h, pid);

        var approved = await Run(h, "tl", "approve", p.Id, "--reason", "part of the task");
        Assert.Equal(0, approved.ExitCode);
        Assert.Contains("the human can block it until", approved.Out);
        Assert.Contains("part of the task", (await Run(h, "human", "list")).Out);

        var blocked = await Run(h, "human", "block", p.Id, "--reason", "not now", "--json");
        Assert.Equal(0, blocked.ExitCode);
        Assert.Equal("blocked", (string?)JsonNode.Parse(blocked.Out)!["state"]);
    }

    [Fact]
    public async Task A_lead_passes_a_request_to_the_human_who_approves_it()
    {
        var (h, pid) = await StartAsync();
        await using var _ = h;
        var p = await AskAsync(h, pid);

        Assert.Contains("human", (await Run(h, "tl", "escalate", p.Id, "--reason", "not mine to say")).Out);
        var late = await Run(h, "tl", "approve", p.Id, "--reason", "changed my mind");
        Assert.NotEqual(0, late.ExitCode);

        var approved = await Run(h, "human", "approve", p.Id, "--json");
        Assert.Equal(0, approved.ExitCode);
        Assert.Equal("allowed", (string?)JsonNode.Parse(approved.Out)!["state"]);
    }

    [Fact]
    public async Task Refused_answers_say_why()
    {
        var (h, pid) = await StartAsync();
        await using var _ = h;
        var p = await AskAsync(h, pid);

        async Task Refused(string agent, string says, params string[] args)
        {
            var res = await Run(h, agent, args);
            Assert.NotEqual(0, res.ExitCode);
            Assert.Contains(says, res.Error);
        }
        await Refused("tl", "reason", "approve", p.Id);
        await Refused("tl", "approves, denies or escalates", "block", p.Id, "--reason", "x");
        await Refused("be-dev", "Only a lead", "approve", p.Id, "--reason", "mine");
        await Refused("human", "deny the request instead", "block", p.Id);
        await Refused("human", "does not exist", "approve", "01NOPE");
    }

    [Fact]
    public void An_agent_s_own_permission_commands_run_without_a_question_but_block_is_the_human_s()
    {
        var rules = ClaudeAdapter.BaseRules("tl");
        Assert.All(["list", "approve", "deny", "escalate"], c => Assert.Contains($"Bash(team --as tl permission {c}:*)", rules));
        Assert.DoesNotContain(rules, r => r.Contains("permission block", StringComparison.Ordinal) || r.Contains("permission:", StringComparison.Ordinal));
    }
}
