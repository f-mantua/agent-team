using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests.Mcp;

public class ContractToolsTests
{
    [Fact]
    public async Task Publish_get_list_and_subscribe()
    {
        await using var app = await TestApp.StartAsync();
        var (_, dev, tester) = await app.TwoAgentsAsync();
        await using var _ = dev;
        await using var __ = tester;

        var v1 = (await dev.CallAsync(McpToolNames.PublishContract, new { name = "login-api", content = "POST /login", description = "API di login" }))
            .Ok<ContractVersionDto>();
        Assert.Equal(1, v1.Version);
        Assert.Equal("dev-1", v1.PublishedBy);

        var sub = (await tester.CallAsync(McpToolNames.SubscribeContract, new { name = "login-api" })).Ok<ContractDto>();
        Assert.Equal("login-api", sub.Name);
        Assert.Contains("tester", sub.Subscribers);

        var v2 = (await dev.CallAsync(McpToolNames.PublishContract, new { name = "login-api", content = "POST /v2/login", summary = "v2" }))
            .Ok<ContractVersionDto>();
        Assert.Equal(2, v2.Version);
        var notice = Assert.Single((await tester.CallAsync(McpToolNames.ReadInbox)).Ok<List<MessageDto>>());
        Assert.Equal(MessageType.Contract, notice.Type);

        Assert.Equal("POST /v2/login", (await tester.CallAsync(McpToolNames.GetContract, new { name = "login-api" })).Ok<ContractVersionDto>().Content);
        Assert.Equal("POST /login", (await tester.CallAsync(McpToolNames.GetContract, new { name = "login-api", version = 1 })).Ok<ContractVersionDto>().Content);
        var list = (await tester.CallAsync(McpToolNames.ListContracts)).Ok<List<ContractDto>>();
        Assert.Equal(2, Assert.Single(list).LatestVersion);
    }

    [Fact]
    public async Task Contract_errors()
    {
        await using var app = await TestApp.StartAsync();
        var (_, dev, tester) = await app.TwoAgentsAsync();
        await using var _ = dev;
        await using var __ = tester;

        (await dev.CallAsync(McpToolNames.GetContract, new { name = "missing" })).Error(ErrorCodes.ContractNotFound);
        (await dev.CallAsync(McpToolNames.SubscribeContract, new { name = "missing" })).Error(ErrorCodes.ContractNotFound);
        (await dev.CallAsync(McpToolNames.PublishContract, new { name = "api", content = "x" })).Ok<ContractVersionDto>();
        (await dev.CallAsync(McpToolNames.GetContract, new { name = "api", version = 9 })).Error(ErrorCodes.ContractNotFound);
        (await dev.CallAsync(McpToolNames.PublishContract, new { name = "Bad Name!", content = "x" })).Error(ErrorCodes.ValidationError);
        (await dev.CallAsync(McpToolNames.PublishContract, new { name = "big", content = new string('x', 300 * 1024) })).Error(ErrorCodes.MessageTooLarge);
    }
}
