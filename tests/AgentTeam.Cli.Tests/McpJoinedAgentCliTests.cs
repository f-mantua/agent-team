using System.Net.Http.Json;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests;

/// <summary>
/// An agent that joined only through the MCP `join` tool (no CLI token saved) must be able to use
/// `team --as <name> wait` in the background right away: the CLI resumes the session by itself.
/// Found in a real trial with Copilot CLI (background wait failed with unauthorized).
/// </summary>
public class McpJoinedAgentCliTests
{
    private static async Task JoinWithoutCliAsync(CliHarness h, string projectId, string name, string role)
    {
        using var http = new HttpClient(h.Handler, disposeHandler: false) { BaseAddress = new Uri("http://localhost/") };
        var res = await http.PostAsJsonAsync(Routes.Join.Replace("{projectId}", projectId, StringComparison.Ordinal),
            new JoinRequest { Name = name, Role = role, CliKind = CliKind.Copilot }, TeamJson.Options);
        res.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Agent_joined_only_via_mcp_can_wait_from_cli()
    {
        await using var h = await CliHarness.StartAsync();
        var projectId = await h.SetupProjectAsync();
        await JoinWithoutCliAsync(h, projectId, "dev-be", "dev");
        await h.RunAsync("send", "dev-be", "take T-9");

        var res = await h.RunAsync("--as", "dev-be", "wait", "--timeout", "5");

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Contains("take T-9", res.Out);
    }

    [Fact]
    public async Task Resumed_cli_session_keeps_role_and_team_and_is_saved()
    {
        await using var h = await CliHarness.StartAsync();
        var projectId = await h.SetupProjectAsync();
        await JoinWithoutCliAsync(h, projectId, "dev-be", "dev");

        await h.RunAsync("--as", "dev-be", "inbox");
        var members = (await h.RunAsync("--as", "dev-be", "members", "--json")).Json<List<AgentDto>>();

        var agent = Assert.Single(members, a => a.Name == "dev-be");
        Assert.Equal("dev", agent.Role);
        Assert.Equal(CliKind.Copilot, agent.CliKind);
        Assert.NotNull(new Config.CredentialStore(h.Dirs.DataDir).Get(projectId, "dev-be"));
    }

    [Fact]
    public async Task Unknown_agent_still_gets_unauthorized()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();

        var res = await h.RunAsync("--as", "nobody", "inbox");

        Assert.Equal(3, res.ExitCode);
        Assert.Contains("team join nobody", res.Error);
    }
}
