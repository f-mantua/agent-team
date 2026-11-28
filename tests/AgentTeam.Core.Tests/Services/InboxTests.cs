using AgentTeam.Contracts;

namespace AgentTeam.Core.Tests.Services;

public class InboxTests
{
    private static Task<Team1> DevTesterAsync() => Team1.CreateAsync(("dev-1", "dev", "default"), ("tester", "tester", "default"));

    [Fact]
    public async Task Inbox_orders_directives_first_then_priority_then_arrival()
    {
        var t = await DevTesterAsync();
        var low = (await t.SendAsync("dev-1", "tester", "low", priority: Priority.Low)).Message;
        var normal1 = (await t.SendAsync("dev-1", "tester", "n1")).Message;
        var urgent = (await t.SendAsync("dev-1", "tester", "urgent", priority: Priority.Urgent)).Message;
        var normal2 = (await t.SendAsync("dev-1", "tester", "n2")).Message;
        var directive = (await t.SendAsync("human", "tester", "stop", type: MessageType.Directive, priority: Priority.Low)).Message;
        var high = (await t.SendAsync("dev-1", "tester", "high", priority: Priority.High)).Message;

        var inbox = await t.Core.Messaging.InboxAsync(t["tester"]);

        Assert.Equal([directive.Id, urgent.Id, high.Id, normal1.Id, normal2.Id, low.Id], inbox.Select(m => m.Id));
    }

    [Fact]
    public async Task Reading_marks_delivered_but_does_not_ack()
    {
        var t = await DevTesterAsync();
        await t.SendAsync("dev-1", "tester");

        var first = Assert.Single(await t.Core.Messaging.InboxAsync(t["tester"]));
        Assert.NotNull(first.Receipt!.DeliveredAt);
        Assert.Null(first.Receipt.AckedAt);
        Assert.Single(await t.Core.Messaging.InboxAsync(t["tester"]));
    }

    [Fact]
    public async Task Ack_removes_from_unacked_and_is_idempotent()
    {
        var t = await DevTesterAsync();
        var m1 = (await t.SendAsync("dev-1", "tester")).Message;
        var m2 = (await t.SendAsync("dev-1", "tester")).Message;

        await t.Core.Messaging.AckAsync(t["tester"], [m1.Id]);
        await t.Core.Messaging.AckAsync(t["tester"], [m1.Id]);

        Assert.Equal(m2.Id, Assert.Single(await t.Core.Messaging.InboxAsync(t["tester"])).Id);
        var all = await t.Core.Messaging.InboxAsync(t["tester"], unackedOnly: false);
        Assert.NotNull(all.Single(m => m.Id == m1.Id).Receipt!.AckedAt);
        Assert.Contains(await t.Core.Events.ListAsync(t.ProjectId, null, 100), e => e.Kind == EventKinds.MessageAcked);
    }

    [Fact]
    public async Task Inbox_limit_is_applied()
    {
        var t = await DevTesterAsync();
        for (var i = 0; i < 5; i++)
        {
            await t.SendAsync("dev-1", "tester", $"m{i}");
        }
        Assert.Equal(3, (await t.Core.Messaging.InboxAsync(t["tester"], limit: 3)).Count);
    }

    [Fact]
    public async Task Sender_sees_receipts_recipient_sees_own_receipt_others_not_found()
    {
        var t = await Team1.CreateAsync(("dev-1", "dev", "default"), ("tester", "tester", "default"), ("dev-2", "dev", "default"));
        var m = (await t.SendAsync("dev-1", "tester")).Message;
        await t.Core.Messaging.AckAsync(t["tester"], [m.Id]);

        var bySender = await t.Core.Messaging.GetAsync(t["dev-1"], m.Id);
        var receipt = Assert.Single(bySender.Receipts!);
        Assert.Equal("tester", receipt.Agent);
        Assert.NotNull(receipt.AckedAt);

        var byRecipient = await t.Core.Messaging.GetAsync(t["tester"], m.Id);
        Assert.Null(byRecipient.Receipts);
        Assert.NotNull(byRecipient.Receipt!.AckedAt);

        Assert.NotNull((await t.Core.Messaging.GetAsync(t["human"], m.Id)).Receipts);
        var ex = await Assert.ThrowsAsync<AgentTeam.Core.Domain.TeamException>(() => t.Core.Messaging.GetAsync(t["dev-2"], m.Id));
        Assert.Equal(ErrorCodes.MessageNotFound, ex.Code);
    }
}
