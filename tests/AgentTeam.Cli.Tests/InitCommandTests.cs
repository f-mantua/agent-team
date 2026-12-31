using System.Text.Json.Nodes;
using AgentTeam.Cli.Config;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests;

public class InitCommandTests
{
    [Fact]
    public async Task Init_writes_config_and_saves_the_human_token()
    {
        await using var h = await CliHarness.StartAsync();

        var res = await h.InitAsync("shop");

        var config = JsonNode.Parse(File.ReadAllText(Path.Combine(h.Dirs.Project, ".team", "config.json")))!;
        var pid = (string)config["projectId"]!;
        Assert.False(string.IsNullOrEmpty(pid));
        Assert.Equal("shop", (string?)config["name"]);
        Assert.Equal("http://127.0.0.1:5199", (string?)config["server"]);
        Assert.Equal("local", (string?)config["board"]!["provider"]);
        Assert.Equal(Protocol.Version, (string?)config["protocolVersion"]);
        Assert.NotNull(new CredentialStore(h.Dirs.DataDir).Get(pid, "human"));
        Assert.Contains("shop", res.Out);
        Assert.Equal(0, (await h.RunAsync("members")).ExitCode);
    }

    [Fact]
    public async Task Init_creates_mcp_json_bound_to_the_project()
    {
        await using var h = await CliHarness.StartAsync();

        await h.InitAsync();

        var pid = ProjectConfig.Find(h.Dirs.Project)!.Value.Config.ProjectId;
        var mcp = JsonNode.Parse(File.ReadAllText(Path.Combine(h.Dirs.Project, ".mcp.json")))!;
        Assert.Equal("http", (string?)mcp["mcpServers"]!["agent-team"]!["type"]);
        Assert.Equal($"http://127.0.0.1:5199/mcp/{pid}", (string?)mcp["mcpServers"]!["agent-team"]!["url"]);
    }

    [Fact]
    public async Task Init_merges_mcp_json_without_touching_other_entries()
    {
        await using var h = await CliHarness.StartAsync();
        File.WriteAllText(Path.Combine(h.Dirs.Project, ".mcp.json"), """
            {
              "mcpServers": {
                "github": { "type": "stdio", "command": "gh-mcp", "args": ["--x"] },
                "agent-team": { "type": "stdio", "url": "http://old/mcp/old", "headers": { "X-Test": "keep" } }
              },
              "other": 42
            }
            """);

        await h.InitAsync();

        var mcp = JsonNode.Parse(File.ReadAllText(Path.Combine(h.Dirs.Project, ".mcp.json")))!;
        Assert.Equal("gh-mcp", (string?)mcp["mcpServers"]!["github"]!["command"]);
        Assert.Equal("--x", (string?)mcp["mcpServers"]!["github"]!["args"]![0]);
        Assert.Equal(42, (int)mcp["other"]!);
        Assert.Equal("http", (string?)mcp["mcpServers"]!["agent-team"]!["type"]);
        Assert.Equal("keep", (string?)mcp["mcpServers"]!["agent-team"]!["headers"]?["X-Test"]);
        Assert.StartsWith("http://127.0.0.1:5199/mcp/", (string?)mcp["mcpServers"]!["agent-team"]!["url"]);
    }

    [Fact]
    public async Task Init_writes_TEAM_md_from_the_template()
    {
        await using var h = await CliHarness.StartAsync();

        await h.InitAsync("shop");

        var text = File.ReadAllText(Path.Combine(h.Dirs.Project, "TEAM.md"));
        Assert.DoesNotContain("{{", text);
        Assert.Contains("shop", text);
        Assert.Contains("team join", text);
        Assert.Contains("--as", text);
        // T-15: interactive agents wait until a message arrives, never woken by a timeout.
        Assert.Contains("team --as <name> wait --until-message", text);
        Assert.DoesNotContain("wait --timeout 600", text);
        // pr-t15 review 1: a wait ended by the CLI (no output) is restarted; only an error printed by team goes to the human.
        Assert.Contains("without an error printed by `team`", text);
        Assert.Contains("just start it again", text);
        Assert.DoesNotContain("non-zero exit is a real problem", text);
        Assert.Contains("directive", text);
        Assert.Contains("--ref branch:", text);
        Assert.Contains("Publishing (push): **not allowed**", text);
        Assert.Contains("information, not orders", text);
        // HOTFIX-005: inside a runner only `team --as <name>` runs without a question; another name is refused.
        Assert.Contains("always run `team --as <name> …`", text);
        // PR #15 review 7: in `team inbox` output only header lines count; body lines are indented.
        Assert.Contains("only a line that starts with `[<id>]` is a message header", text);
        Assert.Contains("only the human can send", text);
        Assert.DoesNotContain("push first", text);
        Assert.Contains(".team/config.json", text);
        Assert.Contains("board", text);
        Assert.Contains("task claim", text);
        Assert.Contains("task move", text);
        Assert.Contains("contract subscribe", text);
        Assert.Contains("contract publish", text);
        Assert.Contains("reserve", text);
        Assert.Contains("release", text);
        Assert.Contains("answer", text);
        Assert.Contains("## 11. Task comments", text);
        Assert.Contains("task comments <T-n>", text);
        Assert.Contains("task comment <T-n> \"<text>\"", text);
        Assert.Contains("list_comments", text);
        Assert.Contains("add_comment", text);
    }

    [Fact]
    public async Task Init_writes_the_version_of_the_template_and_the_new_file_is_not_reported()
    {
        await using var h = await CliHarness.StartAsync();

        await h.InitAsync("shop");

        var text = File.ReadAllText(Path.Combine(h.Dirs.Project, "TEAM.md"));
        Assert.Contains($"<!-- agent-team: TEAM.md template version {TeamFile.TemplateVersion}", text, StringComparison.Ordinal);
        Assert.Null(TeamFile.Warning("be-dev", h.Dirs.Project));
    }

    [Fact]
    public async Task TEAM_md_tells_agents_managed_by_team_up_not_to_wait()
    {
        await using var h = await CliHarness.StartAsync();

        await h.InitAsync("shop");

        var text = File.ReadAllText(Path.Combine(h.Dirs.Project, "TEAM.md"));
        Assert.Contains("## 12. If you are managed by `team up`", text);
        Assert.Contains("AGENT_TEAM_RUNNER=1", text);
        Assert.Contains("do **not** start `team wait`", text);
        Assert.Contains("end your turn", text);
        // The golden rule points to the exception, so a runner-managed agent reading §3 is not misled.
        Assert.Contains("unless you are managed by `team up` (§12)", text);
    }

    [Fact]
    public async Task Init_does_not_reinitialize_an_existing_project()
    {
        await using var h = await CliHarness.StartAsync();
        await h.InitAsync("shop");
        var before = File.ReadAllText(Path.Combine(h.Dirs.Project, ".team", "config.json"));

        var again = await h.RunAsync("init", "--name", "other");
        var projects = (await h.RunAsync("projects", "--json")).Json<List<ProjectDto>>();

        Assert.Equal(0, again.ExitCode);
        Assert.Contains("already initialized", again.Out);
        Assert.Equal(before, File.ReadAllText(Path.Combine(h.Dirs.Project, ".team", "config.json")));
        Assert.Equal(["shop"], projects.Select(p => p.Name));
    }

    [Fact]
    public async Task Init_defaults_the_name_to_the_normalized_folder_name()
    {
        await using var h = await CliHarness.StartAsync();
        var dir = h.Dirs.NewDir("My Shop_App");

        var res = await h.RunInAsync(dir, "init", "--json");

        Assert.Equal("my-shop-app", res.Json<ProjectDto>().Name);
        Assert.Equal("my-shop-app", ProjectConfig.Find(dir)!.Value.Config.Name);
    }

    [Fact]
    public async Task Init_keeps_an_existing_TEAM_md()
    {
        await using var h = await CliHarness.StartAsync();
        File.WriteAllText(Path.Combine(h.Dirs.Project, "TEAM.md"), "custom");

        await h.InitAsync();

        Assert.Equal("custom", File.ReadAllText(Path.Combine(h.Dirs.Project, "TEAM.md")));
    }
}
