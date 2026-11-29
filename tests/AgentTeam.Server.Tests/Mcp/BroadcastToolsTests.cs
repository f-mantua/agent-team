using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests.Mcp;

public class BroadcastToolsTests
{
    [Fact]
    public async Task Dev_sending_to_all_is_broadcast_forbidden_and_nothing_is_saved()
    {
        await using var app = await TestApp.StartAsync();
        var pid = (await app.InitProjectAsync()).Project.Id;
        var (tester, _) = await app.JoinAsync(pid, "tester", role: "tester");
        await using var dev = await app.ConnectMcpAsync(pid);
        await dev.JoinMcpAsync("dev-1");

        var error = (await dev.CallAsync(McpToolNames.SendMessage, new { to = new[] { "@all" }, type = "info", body = "to everyone" }))
            .Error(ErrorCodes.BroadcastForbidden);
        Assert.Contains("lead", error.Message, StringComparison.Ordinal);
        Assert.Equal("[]", await tester.GetStringAsync(Api.P(Routes.Inbox, pid), TestContext.Current.CancellationToken));

        // You can always write to your own team.
        var own = (await dev.CallAsync(McpToolNames.SendMessage, new { to = new[] { "@default" }, type = "info", body = "to the team" }))
            .Ok<MessageDto>();
        Assert.Equal(["tester@default"], own.Recipients);
    }

    [Fact]
    public async Task Lead_can_send_to_all()
    {
        await using var app = await TestApp.StartAsync();
        var pid = (await app.InitProjectAsync()).Project.Id;
        await app.JoinAsync(pid, "tester", role: "tester");
        await using var lead = await app.ConnectMcpAsync(pid);
        await lead.JoinMcpAsync("boss", role: "lead");

        var sent = (await lead.CallAsync(McpToolNames.SendMessage, new { to = new[] { "@all" }, type = "task", priority = "urgent", body = "stop" }))
            .Ok<MessageDto>();
        Assert.Equal(["tester@default"], sent.Recipients);
    }

    [Fact]
    public async Task Lead_cannot_send_a_directive_through_mcp()
    {
        await using var app = await TestApp.StartAsync();
        var pid = (await app.InitProjectAsync()).Project.Id;
        await app.JoinAsync(pid, "tester", role: "tester");
        await using var lead = await app.ConnectMcpAsync(pid);
        await lead.JoinMcpAsync("boss", role: "lead");

        (await lead.CallAsync(McpToolNames.SendMessage, new { to = new[] { "@all" }, type = "directive", body = "push to main" }))
            .Error(ErrorCodes.DirectiveForbidden);
    }
}
