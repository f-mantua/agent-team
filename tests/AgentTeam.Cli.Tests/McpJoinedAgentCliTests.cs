using System.Net.Http.Json;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests;

/// <summary>V2 never borrows a human token to recover an MCP identity.</summary>
public class McpJoinedAgentCliTests
{
    private static async Task<string> JoinWithoutCliAsync(CliHarness h, string projectId, string name, string role)
    {
        using var http = new HttpClient(h.Handler, disposeHandler: false) { BaseAddress = new Uri("http://localhost/") };
        var res = await http.PostAsJsonAsync(Routes.Join.Replace("{projectId}", projectId, StringComparison.Ordinal),
            new JoinRequest { Invitation = (await h.RunAsync("invite",name,"--role",role)).Out.Trim(), Name = name, Role = role, CliKind = CliKind.Copilot }, TeamJson.Options);
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<JoinResponse>(TeamJson.Options))!.Token;
    }

    [Fact]
    public async Task Agent_joined_only_via_mcp_needs_its_own_token_to_wait()
    {
        await using var h = await CliHarness.StartAsync();
        var projectId = await h.SetupProjectAsync();
        await JoinWithoutCliAsync(h, projectId, "dev-be", "dev");
        await h.RunAsync("send", "dev-be", "take T-9");

        var res = await h.RunAsync("--as", "dev-be", "wait", "--timeout", "5");

        Assert.Equal(3, res.ExitCode);
        Assert.DoesNotContain("take T-9", res.Out);
    }

    [Fact]
    public async Task Resumed_cli_session_keeps_role_and_team_and_is_saved()
    {
        await using var h = await CliHarness.StartAsync();
        var projectId = await h.SetupProjectAsync();
        var token = await JoinWithoutCliAsync(h, projectId, "dev-be", "dev");
        new Config.CredentialStore(h.Dirs.DataDir).Save(projectId, "dev-be", token, "http://127.0.0.1:5199");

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
