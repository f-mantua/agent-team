using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Tests;

public sealed class SessionPolicyTests
{
    [Fact]
    public async Task Quotas_are_per_actor_and_reset_at_one_minute()
    {
        var t = await Team1.CreateAsync(("alice","dev","default"), ("bob","dev","default"));
        Task Send(string name) => t.Core.Messaging.SendAsync(t[name],
            new SendMessageRequest { Type = MessageType.Info, To = ["human"], Body = "update" });
        for (var i = 0; i < 60; i++) await Send("alice");
        Assert.Equal("rate_limited", (await Assert.ThrowsAsync<TeamException>(() => Send("alice"))).Code);
        var rejected = await Assert.ThrowsAsync<TeamException>(() => t.Core.Tasks.CreateAsync(t["alice"],
            new CreateTaskRequest { Title = "over quota", Assignee = "bob" }));
        Assert.Equal(ErrorCodes.RateLimited, rejected.Code);
        Assert.Empty(await t.Core.Tasks.ListAsync(t["alice"]));
        var task = await t.Core.Tasks.CreateAsync(t["alice"], new CreateTaskRequest { Title = "unassigned" });
        var blocked = await Assert.ThrowsAsync<TeamException>(() => t.Core.Tasks.UpdateStatusAsync(t["alice"], task.Id,
            new UpdateTaskStatusRequest { Status = TaskState.Blocked, Reason = "waiting", ExpectedVersion = task.Version }));
        Assert.Equal(ErrorCodes.RateLimited, blocked.Code);
        var unchanged = await t.Core.Tasks.GetAsync(t["alice"], task.Id);
        Assert.Equal(task.Version, unchanged.Version);
        Assert.Equal(TaskState.Todo, unchanged.Status);
        await Send("bob");
        t.H.Time.Advance(TimeSpan.FromMinutes(1));
        await Send("alice");
    }

    [Fact]
    public async Task Full_credential_expires_at_thirty_days()
    {
        var h = new CoreHarness();
        var p = await h.InitProjectAsync();
        h.Time.Advance(TimeSpan.FromDays(30));
        await Assert.ThrowsAsync<TeamException>(() => h.Core.Agents.ResolveAsync(p.Project.Id,p.HumanToken));
        // T-36 #21: renewal is over, the offline reset is the way back.
        await Assert.ThrowsAsync<TeamException>(() => h.Core.Sessions.RenewAsync(p.Project.Id,p.HumanToken,default));
        string? secret = null;
        var reset = await h.Core.Admission.ResetHumanAsync(p.Project.Id,(_,s) => secret = s,default);
        Assert.Equal(h.Time.GetUtcNow().AddDays(30),reset.ExpiresAt);
        Assert.True((await h.Core.Agents.ResolveAsync(p.Project.Id,secret)).IsHuman);
    }

    [Fact]
    public async Task A_reset_that_cannot_store_the_new_credential_changes_nothing()
    {
        var h = new CoreHarness();
        var p = await h.InitProjectAsync();
        await Assert.ThrowsAsync<IOException>(() => h.Core.Admission.ResetHumanAsync(p.Project.Id,(_,_) => throw new IOException(),default));
        Assert.True((await h.Core.Agents.ResolveAsync(p.Project.Id,p.HumanToken)).IsHuman);
    }
}
