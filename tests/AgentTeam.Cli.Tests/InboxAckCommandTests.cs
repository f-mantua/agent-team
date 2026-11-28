using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests;

public class InboxAckCommandTests
{
    [Fact]
    public async Task Inbox_ack_reads_and_confirms_in_one_step()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("dev-1");
        await h.JoinAsync("tester", "tester");
        await h.RunAsync("--as", "dev-1", "send", "tester", "one");
        await h.RunAsync("--as", "dev-1", "send", "tester", "two");

        var read = (await h.RunAsync("--as", "tester", "--json", "inbox", "--ack")).Json<List<MessageDto>>();

        Assert.Equal(2, read.Count);
        Assert.All(read, m => Assert.NotNull(m.Receipt!.AckedAt));
        Assert.Empty((await h.RunAsync("--as", "tester", "--json", "inbox")).Json<List<MessageDto>>());
    }
}
