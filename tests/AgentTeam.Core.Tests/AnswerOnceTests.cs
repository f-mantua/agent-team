using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Tests;

/// <summary>
/// 007 T012 (research R6): the human answers a question addressed to the human at most once, and not after it
/// expired, whichever way the answer is sent (answer operation, plain send with type answer).
/// </summary>
public class AnswerOnceTests
{
    private static Task<Team1> DevAsync() => Team1.CreateAsync(("dev-1", "dev", "default"), ("dev-2", "dev", "default"));

    private static async Task<MessageDto> AskHumanAsync(Team1 t, TimeSpan? expiresIn = null, string from = "dev-1") =>
        (await t.Core.Messaging.SendAsync(t[from], new SendMessageRequest
        {
            To = ["human"],
            Type = MessageType.Question,
            Body = "may I run the tests?",
            ExpiresAt = expiresIn is { } d ? t.H.Time.GetUtcNow().Add(d) : null,
        })).Message;

    private static Task<MessageDto> HumanAnswersAsync(Team1 t, string questionId, string body = "yes") =>
        t.Core.Questions.AnswerAsync(t["human"], questionId, body);

    [Fact]
    public async Task The_first_answer_from_the_human_goes_through()
    {
        var t = await DevAsync();
        var q = await AskHumanAsync(t);

        var a = await HumanAnswersAsync(t, q.Id);

        Assert.Equal(MessageType.Answer, a.Type);
        Assert.Equal(q.Id, a.ReplyTo);
    }

    [Fact]
    public async Task A_second_answer_from_the_human_is_refused_with_who_and_when()
    {
        var t = await DevAsync();
        var q = await AskHumanAsync(t);
        var first = await HumanAnswersAsync(t, q.Id, "yes");
        t.H.Time.Advance(TimeSpan.FromMinutes(1));

        var ex = await Assert.ThrowsAsync<TeamException>(() => HumanAnswersAsync(t, q.Id, "no"));

        Assert.Equal(ErrorCodes.AlreadyAnswered, ex.Code);
        var details = ex.Details!.ToJsonString();
        Assert.Contains("human", details, StringComparison.Ordinal);
        Assert.Contains(first.CreatedAt.ToString("yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture), details, StringComparison.Ordinal);
        Assert.Single(await t.Core.Messaging.GetThreadAsync(t["dev-1"], q.Thread), m => m.Type == MessageType.Answer);
    }

    [Fact]
    public async Task A_plain_send_of_an_answer_obeys_the_same_rule()
    {
        var t = await DevAsync();
        var q = await AskHumanAsync(t);
        await HumanAnswersAsync(t, q.Id);

        var ex = await Assert.ThrowsAsync<TeamException>(() => t.Core.Messaging.SendAsync(t["human"], new SendMessageRequest
        {
            To = ["dev-1"],
            Type = MessageType.Answer,
            Body = "no",
            ReplyTo = q.Id,
        }));

        Assert.Equal(ErrorCodes.AlreadyAnswered, ex.Code);
    }

    [Fact]
    public async Task Two_answers_at_the_same_time_leave_exactly_one()
    {
        var t = await DevAsync();
        var q = await AskHumanAsync(t);

        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(async i =>
        {
            try
            {
                await HumanAnswersAsync(t, q.Id, $"answer {i}");
                return "ok";
            }
            catch (TeamException e)
            {
                return e.Code;
            }
        }));

        Assert.Single(results, r => r == "ok");
        Assert.All(results.Where(r => r != "ok"), r => Assert.Equal(ErrorCodes.AlreadyAnswered, r));
        Assert.Single(await t.Core.Messaging.GetThreadAsync(t["dev-1"], q.Thread), m => m.Type == MessageType.Answer);
    }

    [Fact]
    public async Task An_answer_after_expiresAt_is_refused_with_question_expired()
    {
        var t = await DevAsync();
        var q = await AskHumanAsync(t, TimeSpan.FromMinutes(15));
        t.H.Time.Advance(TimeSpan.FromMinutes(15));

        var ex = await Assert.ThrowsAsync<TeamException>(() => HumanAnswersAsync(t, q.Id));

        Assert.Equal(ErrorCodes.QuestionExpired, ex.Code);
        Assert.Contains("expiresAt", ex.Details!.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain(await t.Core.Messaging.GetThreadAsync(t["dev-1"], q.Thread), m => m.Type == MessageType.Answer);
    }

    [Fact]
    public async Task An_answer_just_before_expiresAt_goes_through()
    {
        var t = await DevAsync();
        var q = await AskHumanAsync(t, TimeSpan.FromMinutes(15));
        t.H.Time.Advance(TimeSpan.FromMinutes(15) - TimeSpan.FromSeconds(1));

        Assert.Equal(MessageType.Answer, (await HumanAnswersAsync(t, q.Id)).Type);
    }

    [Fact]
    public async Task An_answer_after_the_expiry_notice_is_refused_with_question_expired_even_without_expiresAt()
    {
        var t = await DevAsync();
        var q = await AskHumanAsync(t);
        await t.Core.Messaging.SendAsync(t["dev-1"], new SendMessageRequest
        {
            To = ["human"],
            Type = MessageType.Status,
            Body = ExpiryNotice.Body(q.Id),
            ReplyTo = q.Id,
        });

        var ex = await Assert.ThrowsAsync<TeamException>(() => HumanAnswersAsync(t, q.Id));

        Assert.Equal(ErrorCodes.QuestionExpired, ex.Code);
    }

    [Fact]
    public async Task Questions_to_an_agent_are_unchanged_several_answers_allowed()
    {
        var t = await DevAsync();
        var q = (await t.Core.Messaging.SendAsync(t["dev-1"], new SendMessageRequest
        {
            To = ["dev-2"],
            Type = MessageType.Question,
            Body = "which port?",
        })).Message;

        await t.Core.Questions.AnswerAsync(t["dev-2"], q.Id, "5199");
        await t.Core.Questions.AnswerAsync(t["dev-2"], q.Id, "5200");

        Assert.Equal(2, (await t.Core.Messaging.GetThreadAsync(t["dev-1"], q.Thread)).Count(m => m.Type == MessageType.Answer));
    }

    [Fact]
    public async Task An_agent_answer_to_a_question_to_the_human_does_not_close_it()
    {
        var t = await DevAsync();
        var q = await AskHumanAsync(t);

        await t.Core.Questions.AnswerAsync(t["dev-2"], q.Id, "I think yes");

        Assert.Equal(MessageType.Answer, (await HumanAnswersAsync(t, q.Id)).Type);
    }

    [Fact]
    public async Task The_human_answers_a_question_whose_expiry_is_still_ahead()
    {
        var t = await DevAsync();
        var q = await AskHumanAsync(t, TimeSpan.FromHours(1));

        Assert.Equal(MessageType.Answer, (await HumanAnswersAsync(t, q.Id)).Type);
    }
}
