using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Tests.Services;

public class MessagingSendTests
{
    private static Task<Team1> DevTesterAsync() => Team1.CreateAsync(("dev-1", "dev", "default"), ("tester", "tester", "default"));

    [Fact]
    public async Task Send_resolves_recipient_and_builds_envelope()
    {
        var t = await DevTesterAsync();

        var res = await t.Core.Messaging.SendAsync(t["dev-1"], new SendMessageRequest
        {
            To = ["tester"],
            Type = MessageType.Handoff,
            Body = "Login pronto",
            Thread = "login",
            Refs = [new RefDto { Kind = RefKind.Branch, Value = "feat/login", Pushed = true }],
        });

        var m = res.Message;
        Assert.True(res.Created);
        Assert.Equal("dev-1@default", m.From);
        Assert.Equal(["tester"], m.To);
        Assert.Equal(["tester@default"], m.Recipients);
        Assert.Equal(MessageType.Handoff, m.Type);
        Assert.Equal("login", m.Thread);
        Assert.Equal(Priority.Normal, m.Priority);
        Assert.Equal(Protocol.Version, m.ProtocolVersion);
        Assert.Equal(t.ProjectId, m.ProjectId);
        Assert.True(m.Refs[0].Pushed);
    }

    [Fact]
    public async Task Thread_defaults_to_message_id()
    {
        var t = await DevTesterAsync();
        var m = (await t.SendAsync("dev-1", "tester")).Message;
        Assert.Equal(m.Id, m.Thread);
    }

    [Fact]
    public async Task Qualified_and_human_addresses_resolve()
    {
        var t = await DevTesterAsync();
        Assert.Equal(["tester@default"], (await t.SendAsync("dev-1", "tester@default")).Message.Recipients);
        Assert.Equal(["human"], (await t.SendAsync("dev-1", "human")).Message.Recipients);
    }

    [Fact]
    public async Task Unknown_recipient_fails_and_saves_nothing()
    {
        var t = await DevTesterAsync();

        var ex = await Assert.ThrowsAsync<TeamException>(() => t.SendAsync("dev-1", "tester,ghost"));

        Assert.Equal(ErrorCodes.RecipientNotFound, ex.Code);
        Assert.Contains("ghost", ex.Details!.ToJsonString());
        Assert.Empty(await t.Core.Messaging.InboxAsync(t["tester"]));
    }

    [Fact]
    public async Task Agent_in_wrong_team_is_not_found()
    {
        var t = await DevTesterAsync();
        await t.Core.Teams.CreateAsync(t["human"], new CreateTeamRequest { Name = "frontend" });
        var ex = await Assert.ThrowsAsync<TeamException>(() => t.SendAsync("dev-1", "tester@frontend"));
        Assert.Equal(ErrorCodes.RecipientNotFound, ex.Code);
    }

    [Fact]
    public async Task Duplicate_recipients_get_one_copy()
    {
        var t = await DevTesterAsync();
        var m = (await t.SendAsync("dev-1", "tester,tester@default")).Message;
        Assert.Equal(["tester@default"], m.Recipients);
        Assert.Single(await t.Core.Messaging.InboxAsync(t["tester"]));
    }

    [Fact]
    public async Task Body_over_64KB_is_too_large()
    {
        var t = await DevTesterAsync();
        var ex = await Assert.ThrowsAsync<TeamException>(() => t.SendAsync("dev-1", "tester", new string('x', 65537)));
        Assert.Equal(ErrorCodes.MessageTooLarge, ex.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("con spazi")]
    public async Task Invalid_thread_is_rejected(string thread)
    {
        var t = await DevTesterAsync();
        if (thread == "")
        {
            // stringa vuota = thread non indicato
            Assert.NotNull((await t.SendAsync("dev-1", "tester", thread: thread)).Message.Thread);
            return;
        }
        await Assert.ThrowsAsync<TeamException>(() => t.SendAsync("dev-1", "tester", thread: thread));
    }

    [Fact]
    public async Task Same_idempotency_key_returns_the_existing_message()
    {
        var t = await DevTesterAsync();
        var first = await t.SendAsync("dev-1", "tester", key: "k1");
        var second = await t.SendAsync("dev-1", "tester", body: "diverso", key: "k1");

        Assert.False(second.Created);
        Assert.Equal(first.Message.Id, second.Message.Id);
        Assert.Single(await t.Core.Messaging.InboxAsync(t["tester"]));
    }

    [Fact]
    public async Task Reply_to_must_exist_in_the_project()
    {
        var t = await DevTesterAsync();
        var ex = await Assert.ThrowsAsync<TeamException>(() => t.SendAsync("dev-1", "tester", replyTo: "01JDQ000000000000000000000"));
        Assert.Equal(ErrorCodes.MessageNotFound, ex.Code);
    }

    [Fact]
    public async Task Answer_requires_reply_to_a_question()
    {
        var t = await DevTesterAsync();
        var info = (await t.SendAsync("dev-1", "tester")).Message;
        var ex = await Assert.ThrowsAsync<TeamException>(() => t.SendAsync("tester", "dev-1", type: MessageType.Answer, replyTo: info.Id));
        Assert.Equal(ErrorCodes.ValidationError, ex.Code);
    }

    [Fact]
    public async Task Send_records_event_with_message_and_signals_the_recipient()
    {
        var t = await DevTesterAsync();
        var seen = new List<EventDto>();
        using var sub = t.Core.EventStream.Subscribe(null, seen.Add);
        var wait = t.Core.Notifier.WaitForSignalAsync(t.ProjectId, "tester", CancellationToken.None);

        var m = (await t.SendAsync("dev-1", "tester")).Message;

        await wait.WaitAsync(TimeSpan.FromSeconds(1));
        var e = Assert.Single(seen, x => x.Kind == EventKinds.MessageSent);
        Assert.Equal(m.Id, e.Message!.Id);
    }
}
