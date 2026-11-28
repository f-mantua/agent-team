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
}
