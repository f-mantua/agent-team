using AgentTeam.Contracts;
using Microsoft.Extensions.Time.Testing;
using System.Net;
using System.Net.Http.Json;
namespace AgentTeam.Server.Tests;

public class WriteScopeTests
{
    [Theory]
    [InlineData(MessageType.Directive, Priority.Urgent)]
    [InlineData(MessageType.Info, Priority.Normal)]
    public async Task Board_sends_require_write_access_origin_and_a_retry_key(MessageType type, Priority priority)
    {
        var clock = new FakeTimeProvider();
        await using var a = await TestApp.StartAsync(time: clock);
        var init = await a.InitProjectAsync();
        var p = init.Project.Id;
        using var owner = a.ClientWithToken(init.HumanToken);
        var (agent, _) = await a.JoinAsync(p, "alice");
        using var alice = agent;
        var grant = await (await owner.PostJsonAsync(Api.P(Routes.BoardAccess, p), new { write = true, answer = true })).ReadAsync<BoardAccessDto>();
        using var w = a.ClientWithToken(grant.WriteToken!);
        var url = Api.P(Routes.Messages, p);
        var msg = new SendMessageRequest { Type = type, To = ["alice"], Body = "a decision", IdempotencyKey = "board-review", Priority = priority };
        foreach (var b in new[] { grant.Token, grant.AnswerToken! })
        {
            using var c = a.ClientWithToken(b);
            c.DefaultRequestHeaders.Add("Origin", "http://localhost");
            Assert.Equal(HttpStatusCode.Unauthorized, (await c.PostJsonAsync(url, msg)).StatusCode);
        }
        if (type == MessageType.Directive)
            Assert.Equal(HttpStatusCode.Forbidden, (await alice.PostJsonAsync(url, msg)).StatusCode);
        w.DefaultRequestHeaders.Add("Origin", "https://other.invalid");
        Assert.Equal(HttpStatusCode.Forbidden, (await w.PostJsonAsync(url, msg)).StatusCode);
        w.DefaultRequestHeaders.Remove("Origin");
        w.DefaultRequestHeaders.Add("Origin", "http://localhost");
        Assert.Equal(HttpStatusCode.Unauthorized, (await w.PostJsonAsync(Api.P(Routes.BoardAccess, p), new { write = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await w.PostJsonAsync(Api.P(NetworkRoutes.Invitations, p), new InvitationRequest("bob", "dev", "default"))).StatusCode);
        if (type == MessageType.Info)
        {
            foreach (var other in Enum.GetValues<MessageType>().Except([MessageType.Info, MessageType.Directive]))
                Assert.Equal(HttpStatusCode.Forbidden, (await w.PostJsonAsync(url, msg with { Type = other })).StatusCode);
            foreach (var other in Enum.GetValues<Priority>().Where(value => value != Priority.Normal))
                Assert.Equal(HttpStatusCode.Forbidden, (await w.PostJsonAsync(url, msg with { Priority = other })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await w.PostJsonAsync(url, msg with { NoWake = true })).StatusCode);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await w.PostJsonAsync(url, msg with { IdempotencyKey = null })).StatusCode);
        await AssertBoardCannotJoinThreadsAsync(alice, w, url, msg);
        var replies = await Task.WhenAll(w.PostJsonAsync(url, msg), w.PostJsonAsync(url, msg));
        Assert.Single(replies, x => x.StatusCode == HttpStatusCode.Created);
        Assert.Single(replies, x => x.StatusCode == HttpStatusCode.OK);
        var m = await replies[0].ReadAsync<MessageDto>();
        Assert.StartsWith("human", m.From);
        Assert.Equal(type, m.Type);
        Assert.Equal(priority, m.Priority);
        Assert.Equal(m.Id, (await replies[1].ReadAsync<MessageDto>()).Id);
        clock.Advance(TimeSpan.FromHours(8));
        Assert.Equal(HttpStatusCode.Unauthorized, (await w.PostJsonAsync(url, msg)).StatusCode);
    }

    private static async Task AssertBoardCannotJoinThreadsAsync(
        HttpClient agent, HttpClient writer, string url, SendMessageRequest message)
    {
        var question = await (await agent.PostJsonAsync(url, new SendMessageRequest
        {
            To = ["human"], Type = MessageType.Question, Thread = "perm-alice", Body = "Allow this action?"
        })).ReadAsync<MessageDto>();

        var reply = await writer.PostJsonAsync(url, message with { ReplyTo = question.Id, IdempotencyKey = "reply" });
        var thread = await writer.PostJsonAsync(url, message with { Thread = question.Thread, IdempotencyKey = "thread" });
        var other = await writer.PostJsonAsync(url, message with { Thread = "release", IdempotencyKey = "other" });

        Assert.Equal([HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden],
            new[] { reply.StatusCode, thread.StatusCode, other.StatusCode });
    }

    [Fact]
    public async Task Quota_refusal_does_not_assign_the_task()
    {
        var clock=new FakeTimeProvider();
        await using var a=await TestApp.StartAsync(time:clock);
        var init=await a.InitProjectAsync();
        var p=init.Project.Id;
        using var owner=a.ClientWithToken(init.HumanToken);
        var (agent,_)=await a.JoinAsync(p,"alice");
        using var alice=agent;
        var grant=await (await owner.PostJsonAsync(Api.P(Routes.BoardAccess,p),new {write=true})).ReadAsync<BoardAccessDto>();
        using var w=a.ClientWithToken(grant.WriteToken!);
        w.DefaultRequestHeaders.Add("Origin","http://localhost");
        var tasks=Api.P(Routes.Tasks,p);
        var task=await (await w.PostJsonAsync(tasks,new {title="check"})).ReadAsync<TaskDto>();
        var path=tasks+"/"+task.Number;
        for(var i=0;i<60;i++)
            (await owner.PostJsonAsync(Api.P(Routes.Messages,p),new SendMessageRequest { Type=MessageType.Info, To=["alice"], Body="update" })).EnsureSuccessStatusCode();
        var update=await w.PostJsonAsync(path+"/assign",new { assignee="alice",expectedVersion=task.Version });
        var current=await (await owner.GetAsync(path)).ReadAsync<TaskDto>();
        Assert.Equal(HttpStatusCode.TooManyRequests,update.StatusCode);
        Assert.NotNull(update.Headers.RetryAfter);
        Assert.True(current.Version==task.Version && current.Assignee==null, $"429 but version moved from {task.Version} to {current.Version} with assignee {current.Assignee}");
    }
}
