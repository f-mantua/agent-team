using System.Net.Http.Json;
using AgentTeam.Contracts;
using Microsoft.AspNetCore.TestHost;
using ModelContextProtocol.Client;

namespace AgentTeam.Server.Tests.Mcp;

public class McpIsolationTests
{
    [Fact]
    public async Task Sessions_of_different_projects_with_homonymous_agents_never_see_each_other()
    {
        await using var app = await TestApp.StartAsync();
        var a = (await app.InitProjectAsync("alpha")).Project.Id;
        var b = (await app.InitProjectAsync("beta")).Project.Id;
        await app.JoinAsync(a, "tester", role: "tester");
        await app.JoinAsync(a, "alice");
        await using var devA = await app.ConnectMcpAsync(a);
        await using var devB = await app.ConnectMcpAsync(b);
        await using var testerB = await app.ConnectMcpAsync(b);
        await devA.JoinMcpAsync("dev-1");
        await devB.JoinMcpAsync("dev-1");
        await testerB.JoinMcpAsync("tester", role: "tester");

        var sent = (await devA.CallAsync(McpToolNames.SendMessage, new { to = new[] { "tester" }, type = "info", body = "solo alpha", thread = "t1" }))
            .Ok<MessageDto>();
        Assert.Equal(a, sent.ProjectId);

        Assert.Empty((await testerB.CallAsync(McpToolNames.ReadInbox)).Ok<List<MessageDto>>());
        Assert.Empty((await devB.CallAsync(McpToolNames.GetThread, new { thread = "t1" })).Ok<List<MessageDto>>());
        var membersB = (await devB.CallAsync(McpToolNames.ListMembers)).Ok<List<AgentDto>>();
        Assert.DoesNotContain(membersB, m => m.Name == "alice");
        Assert.Equal(["dev-1", "tester"], membersB.Select(m => m.Name).Where(n => n != "human").Order());

        // Il dev-1 di beta è un agente distinto: non ha ripreso quello di alpha.
        var meB = (await devB.CallAsync(McpToolNames.WhoAmI)).Ok<AgentDto>();
        Assert.Equal("dev-1", meB.Name);
        Assert.Empty((await devB.CallAsync(McpToolNames.ReadInbox, new { unackedOnly = false })).Ok<List<MessageDto>>());
    }

    [Fact]
    public async Task Join_on_project_a_never_takes_identity_of_agent_of_b()
    {
        await using var app = await TestApp.StartAsync();
        var a = (await app.InitProjectAsync("alpha")).Project.Id;
        var b = (await app.InitProjectAsync("beta")).Project.Id;
        var (bobB, joinB) = await app.JoinAsync(b, "bob");

        await using var mcpA = await app.ConnectMcpAsync(a);
        var joinA = await mcpA.JoinMcpAsync("bob");

        Assert.False(joinA.Resumed);
        Assert.NotEqual(joinB.Token, joinA.Token);
        // Il token di B resta valido solo in B, quello ottenuto su /mcp/A è rifiutato in B.
        Assert.Equal(200, (int)(await bobB.GetAsync(Api.P(Routes.Me, b), TestContext.Current.CancellationToken)).StatusCode);
        var cross = await app.ClientWithToken(joinA.Token).GetAsync(Api.P(Routes.Me, b), TestContext.Current.CancellationToken);
        await HttpAssert.ErrorAsync(cross, 403, ErrorCodes.ForbiddenProject);
    }

    [Fact]
    public async Task Session_of_project_a_reused_on_url_of_b_is_forbidden_project()
    {
        await using var app = await TestApp.StartAsync();
        var a = (await app.InitProjectAsync("alpha")).Project.Id;
        var b = (await app.InitProjectAsync("beta")).Project.Id;
        await app.JoinAsync(b, "secret-agent");
        await using var mcpA = await app.ConnectMcpAsync(a);
        await mcpA.JoinMcpAsync("dev-1");

        // Stesso Mcp-Session-Id, ma URL del progetto B.
        var http = app.App.GetTestClient();
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(http.BaseAddress!, Routes.Fill(Routes.Mcp, ("projectId", b))),
            TransportMode = HttpTransportMode.StreamableHttp,
            KnownSessionId = mcpA.SessionId,
            OwnsSession = false,
        }, http, loggerFactory: null, ownsHttpClient: true);
        await using var hijack = await McpClient.ResumeSessionAsync(transport, new ResumeClientSessionOptions
        {
            ServerCapabilities = mcpA.ServerCapabilities!,
            ServerInfo = mcpA.ServerInfo!,
            NegotiatedProtocolVersion = mcpA.NegotiatedProtocolVersion!,
        }, cancellationToken: TestContext.Current.CancellationToken);

        var result = await hijack.CallAsync(McpToolNames.ListMembers);
        Assert.DoesNotContain("secret-agent", result.Text(), StringComparison.Ordinal);
        result.Error(ErrorCodes.ForbiddenProject);
        (await hijack.CallAsync(McpToolNames.Join, new { name = "dev-2", role = "dev" })).Error(ErrorCodes.ForbiddenProject);
        var agentsB = await app.ClientWithToken((await app.JoinAsync(b, "checker")).Join.Token)
            .GetFromJsonAsync<List<AgentDto>>(Api.P(Routes.Agents, b), TeamJson.Options, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(agentsB!, x => x.Name == "dev-2");
    }
}
