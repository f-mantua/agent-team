using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Tests.Services;

public class QuestionTests
{
    private static Task<Team1> DevTesterAsync() => Team1.CreateAsync(("dev-1", "dev", "default"), ("tester", "tester", "default"));

    [Fact]
    public async Task Ask_returns_the_answer_when_it_arrives()
    {
        var t = await DevTesterAsync();
        var ask = t.Core.Questions.AskAsync(t["human"], new AskRequest { To = "tester", Body = "a che punto sei?", TimeoutSeconds = 30 });

        var question = Assert.Single(await t.Core.Messaging.InboxAsync(t["tester"]));
        Assert.Equal(MessageType.Question, question.Type);
        var answer = await t.Core.Questions.AnswerAsync(t["tester"], question.Id, "test al 50%");

        var res = await ask.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(question.Id, res.Question.Id);
        Assert.Equal(answer.Id, res.Answer!.Id);
        Assert.Equal(MessageType.Answer, res.Answer.Type);
        Assert.Equal(question.Id, res.Answer.ReplyTo);
        Assert.Equal(question.Thread, res.Answer.Thread);
        Assert.Equal(["human"], res.Answer.Recipients);
    }

    [Fact]
    public async Task Other_messages_do_not_end_the_wait()
    {
        var t = await DevTesterAsync();
        var ask = t.Core.Questions.AskAsync(t["dev-1"], new AskRequest { To = "tester", Body = "q?", TimeoutSeconds = 30 });
        await Task.Delay(50);
        await t.SendAsync("tester", "dev-1", "messaggio qualsiasi");
        await Task.Delay(50);
        Assert.False(ask.IsCompleted);

        var q = (await t.Core.Messaging.InboxAsync(t["tester"])).Single(m => m.Type == MessageType.Question);
        await t.Core.Questions.AnswerAsync(t["tester"], q.Id, "ok");
        Assert.NotNull((await ask.WaitAsync(TimeSpan.FromSeconds(2))).Answer);
    }

    [Fact]
    public async Task Ask_times_out_without_answer()
    {
        var t = await DevTesterAsync();
        var ask = t.Core.Questions.AskAsync(t["human"], new AskRequest { To = "tester", Body = "q?", TimeoutSeconds = 10 });
        await Task.Delay(50);
        t.H.Time.Advance(TimeSpan.FromSeconds(11));

        var res = await ask.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Null(res.Answer);
        Assert.Equal(MessageType.Question, res.Question.Type);
    }

    [Fact]
    public async Task Answer_to_a_non_question_or_invalid_timeout_is_rejected()
    {
        var t = await DevTesterAsync();
        var info = (await t.SendAsync("dev-1", "tester")).Message;

        Assert.Equal(ErrorCodes.ValidationError,
            (await Assert.ThrowsAsync<TeamException>(() => t.Core.Questions.AnswerAsync(t["tester"], info.Id, "x"))).Code);
        Assert.Equal(ErrorCodes.MessageNotFound,
            (await Assert.ThrowsAsync<TeamException>(() => t.Core.Questions.AnswerAsync(t["tester"], "01JDQ000000000000000000000", "x"))).Code);
        Assert.Equal(ErrorCodes.ValidationError,
            (await Assert.ThrowsAsync<TeamException>(() => t.Core.Questions.AskAsync(t["human"], new AskRequest { To = "tester", Body = "q", TimeoutSeconds = 0 }))).Code);
    }
}
