using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests.Mcp;

public class ReadInboxAckTests
{
    [Fact]
    public async Task Read_inbox_with_ack_confirms_the_returned_messages()
    {
        await using var app = await TestApp.StartAsync();
        var (_, dev, tester) = await app.TwoAgentsAsync();
        await dev.CallAsync(McpToolNames.SendMessage, new { to = new[] { "tester" }, type = "info", body = "x" });

        var read = (await tester.CallAsync(McpToolNames.ReadInbox, new { ack = true })).Ok<List<MessageDto>>();

        Assert.NotNull(Assert.Single(read).Receipt!.AckedAt);
        Assert.Empty((await tester.CallAsync(McpToolNames.ReadInbox)).Ok<List<MessageDto>>());
    }
}
