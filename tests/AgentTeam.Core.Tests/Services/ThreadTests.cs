using AgentTeam.Contracts;

namespace AgentTeam.Core.Tests.Services;

public class ThreadTests
{
    [Fact]
    public async Task Thread_history_is_chronological_and_scoped_to_project()
    {
        var t = await Team1.CreateAsync(("dev-1", "dev", "default"), ("tester", "tester", "default"));
        var a = (await t.SendAsync("dev-1", "tester", "handoff", MessageType.Handoff, thread: "login")).Message;
        var b = (await t.SendAsync("tester", "dev-1", "bug", MessageType.Bug, thread: "login")).Message;
        await t.SendAsync("dev-1", "tester", "other-topic", thread: "other");

        var thread = await t.Core.Messaging.GetThreadAsync(t["human"], "login");

        Assert.Equal([a.Id, b.Id], thread.Select(m => m.Id));
        await Assert.ThrowsAsync<AgentTeam.Core.Domain.TeamException>(() => t.Core.Messaging.GetThreadAsync(t["human"], "not valid"));
    }

    [Fact]
    public async Task A_thread_read_can_be_narrowed_to_the_replies_of_one_message()
    {
        // Server 0.3 (T-14, review 9): permit polls the answers to its question, not the whole perm-<agent> thread.
        var t = await Team1.CreateAsync(("dev-1", "dev", "default"), ("tester", "tester", "default"));
        var q1 = (await t.SendAsync("dev-1", "human", "may I?", MessageType.Question, thread: "perm-dev-1")).Message;
        var q2 = (await t.SendAsync("dev-1", "human", "and this?", MessageType.Question, thread: "perm-dev-1")).Message;
        var a1 = (await t.SendAsync("human", "dev-1", "yes", MessageType.Answer, thread: "perm-dev-1", replyTo: q1.Id)).Message;
        await t.SendAsync("human", "dev-1", "no", MessageType.Answer, thread: "perm-dev-1", replyTo: q2.Id);
        var a3 = (await t.SendAsync("tester", "dev-1", "me too", MessageType.Answer, thread: "perm-dev-1", replyTo: q1.Id)).Message;
        // A reply to q1 in another thread is not part of this thread.
        // (From the tester: since 007 the human answers a question to the human only once.)
        await t.SendAsync("tester", "dev-1", "elsewhere", MessageType.Answer, thread: "other", replyTo: q1.Id);

        var replies = await t.Core.Messaging.GetThreadAsync(t["tester"], "perm-dev-1", replyTo: q1.Id);

        Assert.Equal([a1.Id, a3.Id], replies.Select(m => m.Id));
        Assert.Empty(await t.Core.Messaging.GetThreadAsync(t["tester"], "perm-dev-1", replyTo: a1.Id));
        Assert.Empty(await t.Core.Messaging.GetThreadAsync(t["tester"], "perm-dev-1", replyTo: "not-an-id"));
        Assert.Equal(5, (await t.Core.Messaging.GetThreadAsync(t["tester"], "perm-dev-1")).Count);
        var empty = await Assert.ThrowsAsync<AgentTeam.Core.Domain.TeamException>(() => t.Core.Messaging.GetThreadAsync(t["tester"], "perm-dev-1", replyTo: ""));
        Assert.Equal(ErrorCodes.ValidationError, empty.Code);
        var blank = await Assert.ThrowsAsync<AgentTeam.Core.Domain.TeamException>(() => t.Core.Messaging.GetThreadAsync(t["tester"], "perm-dev-1", replyTo: " \t"));
        Assert.Equal(ErrorCodes.ValidationError, blank.Code); // pr-t14 review 3
    }

    [Fact]
    public async Task Any_project_member_can_read_a_thread_it_was_not_addressed_in()
    {
        // Protocol §6b: messages are the project's history, visible to every member.
        var t = await Team1.CreateAsync(("dev-1", "dev", "default"), ("tester", "tester", "default"), ("dev-2", "dev", "default"));
        var m = (await t.SendAsync("dev-1", "tester", "why we chose SQLite", MessageType.Info, thread: "decisions")).Message;

        var thread = await t.Core.Messaging.GetThreadAsync(t["dev-2"], "decisions");

        Assert.Equal([m.Id], thread.Select(x => x.Id));
        Assert.Equal("why we chose SQLite", thread[0].Body);
    }
}
