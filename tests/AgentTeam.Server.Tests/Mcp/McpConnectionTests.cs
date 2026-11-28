using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests.Mcp;

public class McpConnectionTests
{
    [Fact]
    public async Task Connects_to_project_endpoint_with_stateful_session()
    {
        await using var app = await TestApp.StartAsync();
        var pid = (await app.InitProjectAsync()).Project.Id;

        await using var client = await app.ConnectMcpAsync(pid);

        Assert.False(string.IsNullOrEmpty(client.SessionId));
        Assert.NotNull(client.ServerInfo);
        var tools = await client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Contains(tools, t => t.Name == McpToolNames.Join);
    }

    [Fact]
    public async Task Unknown_project_gives_project_not_found_on_first_tool_call()
    {
        await using var app = await TestApp.StartAsync();

        await using var client = await app.ConnectMcpAsync("01NOPROJECT0000000000000000");

        (await client.CallAsync(McpToolNames.WhoAmI)).Error(ErrorCodes.ProjectNotFound);
        (await client.CallAsync(McpToolNames.Join, new { name = "dev-1", role = "dev" })).Error(ErrorCodes.ProjectNotFound);
    }
}
