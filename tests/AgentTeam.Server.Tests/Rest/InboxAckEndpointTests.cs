using System.Net.Http.Json;
using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests.Rest;

public class InboxAckEndpointTests
{
    [Fact]
    public async Task Get_inbox_with_ack_confirms_and_wait_ignores_already_delivered()
    {
        await using var app = await TestApp.StartAsync();
        var pid = (await app.InitProjectAsync()).Project.Id;
        var (dev, _) = await app.JoinAsync(pid, "dev-1");
        var (tester, _) = await app.JoinAsync(pid, "tester", role: "tester");
        await dev.PostJsonAsync(Api.P(Routes.Messages, pid), new SendMessageRequest { To = ["tester"], Type = MessageType.Info, Body = "x" });

        // Letto ma non confermato: wait non si risveglia più per lui.
        await tester.GetAsync(Api.P(Routes.Inbox, pid));
        Assert.Equal(204, (int)(await tester.GetAsync(Api.P(Routes.InboxWait, pid) + "?timeoutSeconds=1")).StatusCode);

        var read = await tester.GetFromJsonAsync<List<MessageDto>>(Api.P(Routes.Inbox, pid) + "?ack=true", TeamJson.Options);
        Assert.NotNull(Assert.Single(read!).Receipt!.AckedAt);
        Assert.Empty((await tester.GetFromJsonAsync<List<MessageDto>>(Api.P(Routes.Inbox, pid), TeamJson.Options))!);
    }
}
