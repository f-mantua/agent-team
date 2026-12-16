using AgentTeam.Contracts;

namespace AgentTeam.Core.Tests.Services;

public class WaitTests
{
    private static Task<Team1> DevTesterAsync() => Team1.CreateAsync(("dev-1", "dev", "default"), ("tester", "tester", "default"));

    [Fact]
    public async Task Returns_immediately_when_unacked_messages_exist()
    {
        var t = await DevTesterAsync();
        await t.SendAsync("dev-1", "tester");

        var got = await t.Core.Messaging.WaitAsync(t["tester"], TimeSpan.FromSeconds(30)).WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Single(got);
    }

    [Fact]
    public async Task Wakes_up_when_a_message_arrives_and_shows_waiting_status()
    {
        var t = await DevTesterAsync();
        var wait = t.Core.Messaging.WaitAsync(t["tester"], TimeSpan.FromSeconds(30));
        await Task.Delay(50);
        Assert.Equal(AgentStatus.Waiting, Assert.Single(await t.Core.Agents.ListAsync(t.ProjectId), a => a.Name == "tester").Status);

        // The clock is fake and never advanced here, so the 30 s timeout cannot fire: completing at all proves the
        // message woke the wait (T-20: the 500 ms wall-clock bound flaked on the shared CI runner).
        var frozen = t.H.Time.GetUtcNow();
        var sent = (await t.SendAsync("dev-1", "tester", "handoff", MessageType.Handoff)).Message;
        var got = await wait.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(sent.Id, Assert.Single(got).Id);
        Assert.Equal(frozen, t.H.Time.GetUtcNow());
        Assert.Equal(AgentStatus.Idle, Assert.Single(await t.Core.Agents.ListAsync(t.ProjectId), a => a.Name == "tester").Status);
    }

    [Fact]
    public async Task Times_out_with_empty_result()
    {
        var t = await DevTesterAsync();
        var wait = t.Core.Messaging.WaitAsync(t["tester"], TimeSpan.FromSeconds(30));
        await Task.Delay(50);

        t.H.Time.Advance(TimeSpan.FromSeconds(31));

        Assert.Empty(await wait.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task Cancellation_does_not_ack()
    {
        var t = await DevTesterAsync();
        using var cts = new CancellationTokenSource();
        var wait = t.Core.Messaging.WaitAsync(t["tester"], TimeSpan.FromSeconds(30), cts.Token);
        await Task.Delay(50);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);

        await t.SendAsync("dev-1", "tester");
        Assert.Single(await t.Core.Messaging.InboxAsync(t["tester"]));
    }

    [Fact]
    public async Task Messages_to_others_do_not_wake_me()
    {
        var t = await Team1.CreateAsync(("dev-1", "dev", "default"), ("tester", "tester", "default"), ("dev-2", "dev", "default"));
        var wait = t.Core.Messaging.WaitAsync(t["tester"], TimeSpan.FromSeconds(30));
        await t.SendAsync("dev-1", "dev-2");
        await Task.Delay(100);
        Assert.False(wait.IsCompleted);
        t.H.Time.Advance(TimeSpan.FromSeconds(31));
        Assert.Empty(await wait.WaitAsync(TimeSpan.FromSeconds(2)));
    }
}

public class WaitOnlyForNewMessagesTests
{
    [Fact]
    public async Task Already_delivered_but_unacked_messages_do_not_wake_wait_again()
    {
        // An agent that forgets the ack must not end up in a loop: wait wakes up only for new messages.
        var t = await Team1.CreateAsync(("dev-1", "dev", "default"), ("tester", "tester", "default"));
        var first = (await t.SendAsync("dev-1", "tester", "first")).Message;
        Assert.Equal(first.Id, Assert.Single(await t.Core.Messaging.WaitAsync(t["tester"], TimeSpan.FromSeconds(30))).Id);

        var again = t.Core.Messaging.WaitAsync(t["tester"], TimeSpan.FromSeconds(30));
        await Task.Delay(100);
        Assert.False(again.IsCompleted);

        var second = (await t.SendAsync("dev-1", "tester", "second")).Message;
        var woke = await again.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(second.Id, Assert.Single(woke).Id);

        // The first one still stays in the inbox until it is acknowledged.
        Assert.Equal(2, (await t.Core.Messaging.InboxAsync(t["tester"])).Count);
    }

    [Fact]
    public async Task Wait_times_out_when_only_old_unacked_messages_exist()
    {
        var t = await Team1.CreateAsync(("dev-1", "dev", "default"), ("tester", "tester", "default"));
        await t.SendAsync("dev-1", "tester");
        await t.Core.Messaging.InboxAsync(t["tester"]);

        var wait = t.Core.Messaging.WaitAsync(t["tester"], TimeSpan.FromSeconds(10));
        await Task.Delay(50);
        t.H.Time.Advance(TimeSpan.FromSeconds(11));

        Assert.Empty(await wait.WaitAsync(TimeSpan.FromSeconds(2)));
    }
}

public class InboxAckTests
{
    [Fact]
    public async Task Inbox_with_ack_returns_and_confirms_in_one_step()
    {
        var t = await Team1.CreateAsync(("dev-1", "dev", "default"), ("tester", "tester", "default"));
        await t.SendAsync("dev-1", "tester", "a");
        await t.SendAsync("dev-1", "tester", "b");

        var read = await t.Core.Messaging.InboxAsync(t["tester"], ack: true);

        Assert.Equal(2, read.Count);
        Assert.All(read, m => Assert.NotNull(m.Receipt!.AckedAt));
        Assert.Empty(await t.Core.Messaging.InboxAsync(t["tester"]));
    }
}
