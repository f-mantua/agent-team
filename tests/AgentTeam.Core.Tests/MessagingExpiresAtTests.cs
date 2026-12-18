using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Tests;

/// <summary>007 T005 (data-model.md Message.expiresAt): only on a `question`, and only in the future.</summary>
public class MessagingExpiresAtTests
{
    private static Task<Team1> DevAsync() => Team1.CreateAsync(("dev-1", "dev", "default"));

    private static SendMessageRequest Request(MessageType type, DateTimeOffset? expiresAt) => new()
    {
        To = ["human"],
        Type = type,
        Body = "may I?",
        ExpiresAt = expiresAt,
    };

    [Fact]
    public async Task A_question_keeps_its_expiresAt_in_the_message_the_inbox_and_the_event()
    {
        var t = await DevAsync();
        var expires = t.H.Time.GetUtcNow().AddMinutes(15);

        var sent = (await t.Core.Messaging.SendAsync(t["dev-1"], Request(MessageType.Question, expires))).Message;

        Assert.Equal(expires, sent.ExpiresAt);
        Assert.Equal(expires, Assert.Single(await t.Core.Messaging.InboxAsync(t["human"])).ExpiresAt);
        Assert.Equal(expires, (await t.Core.Messaging.GetAsync(t["human"], sent.Id)).ExpiresAt);
    }

    [Fact]
    public async Task A_question_without_expiresAt_has_none()
    {
        var t = await DevAsync();

        Assert.Null((await t.Core.Messaging.SendAsync(t["dev-1"], Request(MessageType.Question, null))).Message.ExpiresAt);
    }

    [Theory]
    [InlineData(MessageType.Info)]
    [InlineData(MessageType.Task)]
    [InlineData(MessageType.Status)]
    [InlineData(MessageType.Bug)]
    public async Task Other_types_refuse_expiresAt(MessageType type)
    {
        var t = await DevAsync();

        var ex = await Assert.ThrowsAsync<TeamException>(() =>
            t.Core.Messaging.SendAsync(t["dev-1"], Request(type, t.H.Time.GetUtcNow().AddMinutes(5))));

        Assert.Equal(ErrorCodes.ValidationError, ex.Code);
        Assert.Contains("expiresAt", ex.Details!.ToJsonString(), StringComparison.Ordinal);
        Assert.Empty(await t.Core.Messaging.InboxAsync(t["human"]));
    }

    [Fact]
    public async Task An_expiresAt_that_is_not_after_now_is_refused()
    {
        var t = await DevAsync();
        var now = t.H.Time.GetUtcNow();

        foreach (var at in new[] { now, now.AddSeconds(-1), now.AddDays(-1) })
        {
            var ex = await Assert.ThrowsAsync<TeamException>(() => t.Core.Messaging.SendAsync(t["dev-1"], Request(MessageType.Question, at)));
            Assert.Equal(ErrorCodes.ValidationError, ex.Code);
            Assert.Contains("expiresAt", ex.Details!.ToJsonString(), StringComparison.Ordinal);
        }

        Assert.Empty(await t.Core.Messaging.InboxAsync(t["human"]));
        Assert.NotNull((await t.Core.Messaging.SendAsync(t["dev-1"], Request(MessageType.Question, now.AddSeconds(1)))).Message.ExpiresAt);
    }

}
