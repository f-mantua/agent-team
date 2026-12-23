using AgentTeam.Contracts;
using AgentTeam.Server.Tests.Mcp;

namespace AgentTeam.Server.Tests;

public class QuietMessageTests
{
    [Fact]
    public async Task Only_info_can_be_quiet_and_manual_wait_keeps_it()
    {
        await using var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();
        var pid = init.Project.Id;
        var (agent, _) = await app.JoinAsync(pid, "dev");
        using var human = app.ClientWithToken(init.HumanToken);
        var url = Api.P(Routes.Messages, pid) + "/quiet";
        var quiet = new SendMessageRequest { To = ["dev"], Type = MessageType.Info, Body = "FYI", NoWake = true };
        Assert.False((await human.PostJsonAsync(url, quiet)).IsSuccessStatusCode);
        var inbox = Api.P(Routes.Inbox, pid) + "?managed=true";
        (await agent.GetAsync(inbox)).EnsureSuccessStatusCode();
        Assert.False((await human.PostJsonAsync(url, quiet with { Type = MessageType.Directive })).IsSuccessStatusCode);
        (await human.PostJsonAsync(url, quiet)).EnsureSuccessStatusCode();
        await using var mcp = await app.ConnectMcpAsync(pid);
        await mcp.JoinMcpAsync("sender");
        (await mcp.CallAsync(McpToolNames.SendMessage, quiet)).Ok<MessageDto>();
        Assert.Empty(await (await agent.GetAsync(inbox)).ReadAsync<List<MessageDto>>());
        var wait = Api.P(Routes.InboxWait, pid) + "?timeoutSeconds=1";
        Assert.Equal(204, (int)(await agent.GetAsync(wait + "&managed=true")).StatusCode);
        Assert.Equal(2, (await (await agent.GetAsync(wait)).ReadAsync<List<MessageDto>>()).Count);
    }
}
