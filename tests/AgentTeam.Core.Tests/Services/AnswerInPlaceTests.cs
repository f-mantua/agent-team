using AgentTeam.Contracts;
using AgentTeam.Core.Domain;
using AgentTeam.Core.Services;

namespace AgentTeam.Core.Tests.Services;

/// <summary>Who may still answer a question between agents, and what tells the boards (specs/012-answer-for-agent/data-model.md).</summary>
public class AnswerInPlaceTests
{
    private static Task<Team1> TeamAsync() => Team1.CreateAsync(("dev-1", "dev", "default"), ("architect", "lead", "default"),
        ("tester", "tester", "default"), ("dev-2", "dev", "default"));

    private static async Task<MessageDto> AskAsync(Team1 t, string to = "architect", TimeSpan? expiresIn = null, string from = "dev-1",
        string? thread = null) =>
        (await t.Core.Messaging.SendAsync(t[from], new SendMessageRequest
        {
            To = to.Split(','),
            Type = MessageType.Question,
            Body = "which port?",
            Thread = thread,
            ExpiresAt = t.H.Time.GetUtcNow() + expiresIn,
        })).Message;

    private static Task<MessageDto> AnswerAsync(Team1 t, string by, MessageDto question, string body = "5199") =>
        t.Core.Questions.AnswerAsync(t[by], question.Id, body);

    private static async Task<TeamException> RefusedAsync(Team1 t, string by, MessageDto question, string code, string body = "5200")
    {
        var before = await t.Core.Messaging.GetThreadAsync(t["human"], question.Thread);
        var error = await Assert.ThrowsAsync<TeamException>(() => AnswerAsync(t, by, question, body));
        Assert.Equal(code, error.Code);
        Assert.Equal(before.Count, (await t.Core.Messaging.GetThreadAsync(t["human"], question.Thread)).Count);
        return error;
    }

    private static async Task<List<(string Id, string State)>> ClosedAsync(Team1 t) =>
        [.. (await t.Core.Events.ListAsync(t.ProjectId, null, 1000)).Where(e => e.Kind == EventKinds.QuestionClosed)
            .Select(e => (e.SubjectId!, e.Data!["state"]!.ToString()))];

    [Fact]
    public async Task The_humans_answer_names_whom_it_replaces()
    {
        var t = await TeamAsync();
        var question = await AskAsync(t, "architect,tester,dev-1");

        var answer = await AnswerAsync(t, "human", question);

        Assert.Equal(("human", MessageType.Answer, question.Id, "5199"), (answer.From, answer.Type, answer.ReplyTo, answer.Body));
        Assert.Equal(["dev-1@default"], answer.Recipients);
        // Not the asker, who asked itself too.
        Assert.Equal(["architect@default", "tester@default"], answer.InPlaceOf!);
        var received = Assert.Single(await t.Core.Messaging.InboxAsync(t["dev-1"]), m => m.Type == MessageType.Answer);
        Assert.Equal(answer.InPlaceOf!, received.InPlaceOf!);
    }

    [Fact]
    public async Task Only_an_answer_in_place_names_anyone()
    {
        var t = await TeamAsync();
        var fromArchitect = await AnswerAsync(t, "architect", await AskAsync(t));
        var toHuman = await AnswerAsync(t, "human", await AskAsync(t, "human,architect"));
        var toItself = await AnswerAsync(t, "human", await AskAsync(t, "dev-1"));
        var question = await AskAsync(t);
        var comment = (await t.SendAsync("human", "dev-1", replyTo: question.Id)).Message;

        Assert.All([fromArchitect, toHuman, toItself, comment], m => Assert.Null(m.InPlaceOf));
    }

    [Theory]
    [InlineData("architect")]
    [InlineData("tester")]
    public async Task After_the_human_no_recipient_answers(string recipient)
    {
        var t = await TeamAsync();
        var question = await AskAsync(t, "architect,tester");
        var answer = await AnswerAsync(t, "human", question, "use\n5199");
        t.H.Time.Advance(TimeSpan.FromMinutes(1));

        var error = await RefusedAsync(t, recipient, question, ErrorCodes.AlreadyAnswered);

        Assert.Equal(("human", "use\n5199"), (error.Details!["answeredBy"]!.ToString(), error.Details["answer"]!.ToString()));
        Assert.Equal(answer.CreatedAt, DateTimeOffset.Parse(error.Details["answeredAt"]!.ToString(), null));
        // On one line, so it cannot pass for text of the server.
        Assert.EndsWith(": \"use 5199\"", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_plain_send_of_an_answer_obeys_the_same_rule()
    {
        var t = await TeamAsync();
        var question = await AskAsync(t);
        Assert.NotNull((await t.SendAsync("human", "dev-1", type: MessageType.Answer, replyTo: question.Id)).Message.InPlaceOf);

        var error = await Assert.ThrowsAsync<TeamException>(() => t.SendAsync("architect", "dev-1", type: MessageType.Answer, replyTo: question.Id));

        Assert.Equal(ErrorCodes.AlreadyAnswered, error.Code);
    }

    [Theory]
    [InlineData("architect")]
    [InlineData("dev-2")]
    [InlineData("human")]
    public async Task The_human_does_not_answer_what_anyone_answered(string first)
    {
        var t = await TeamAsync();
        var question = await AskAsync(t);
        var answer = await AnswerAsync(t, first, question);

        var error = await RefusedAsync(t, "human", question, ErrorCodes.AlreadyAnswered);

        Assert.Equal((answer.From, "5199"), (error.Details!["answeredBy"]!.ToString(), error.Details["answer"]!.ToString()));
    }

    [Fact]
    public async Task A_long_answer_is_cut_in_the_message_only()
    {
        var t = await TeamAsync();
        var question = await AskAsync(t);
        var text = new string('x', 600);
        await AnswerAsync(t, "architect", question, text);

        var error = await RefusedAsync(t, "human", question, ErrorCodes.AlreadyAnswered);

        Assert.Equal(text, error.Details!["answer"]!.ToString());
        Assert.EndsWith($": \"{new string('x', 500)}…\"", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Agents_answer_among_themselves_as_before()
    {
        var t = await TeamAsync();
        var question = await AskAsync(t, "architect,tester");
        foreach (var by in new[] { "architect", "architect", "tester", "dev-2" })
        {
            await AnswerAsync(t, by, question);
        }
        var second = await AskAsync(t);
        await AnswerAsync(t, "human", second);

        // An agent that was not asked may add its answer also after the human's.
        Assert.Null((await AnswerAsync(t, "dev-2", second)).InPlaceOf);
    }

    [Fact]
    public async Task Another_reply_of_the_recipient_does_not_stop_the_human()
    {
        var t = await TeamAsync();
        var question = await AskAsync(t);
        await t.SendAsync("architect", "dev-1", replyTo: question.Id);

        Assert.NotNull((await AnswerAsync(t, "human", question)).InPlaceOf);
    }

    [Fact]
    public async Task An_expired_question_is_not_answered_in_place()
    {
        var t = await TeamAsync();
        var question = await AskAsync(t, expiresIn: TimeSpan.FromMinutes(5));
        t.H.Time.Advance(TimeSpan.FromMinutes(5));

        var error = await RefusedAsync(t, "human", question, ErrorCodes.QuestionExpired);

        Assert.Equal(question.ExpiresAt, DateTimeOffset.Parse(error.Details!["expiresAt"]!.ToString(), null));
    }

    [Fact]
    public async Task The_human_answers_the_asker_and_nobody_else()
    {
        var t = await TeamAsync();
        var question = await AskAsync(t);

        var error = await Assert.ThrowsAsync<TeamException>(() => t.SendAsync("human", "tester", type: MessageType.Answer, replyTo: question.Id));

        Assert.Equal((ErrorCodes.ValidationError, "to"), (error.Code, error.Details!["field"]!.ToString()));
    }

    [Fact]
    public async Task Nothing_is_sent_when_the_asker_left()
    {
        var t = await TeamAsync();
        var question = await AskAsync(t);
        await t.Core.Agents.LeaveAsync(t["dev-1"]);

        var error = await RefusedAsync(t, "human", question, ErrorCodes.RecipientNotFound);

        Assert.Contains("nobody to answer", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_question_the_human_asked_keeps_its_rules()
    {
        var t = await TeamAsync();
        var question = await AskAsync(t, "architect", from: "human");
        await t.SendAsync("human", "architect", type: MessageType.Answer, replyTo: question.Id);

        Assert.Null((await AnswerAsync(t, "architect", question)).InPlaceOf);
        Assert.Empty(await ClosedAsync(t));
    }

    [Fact]
    public async Task A_thread_named_like_a_permissions_does_not_make_a_permission_request()
    {
        var t = await TeamAsync();

        Assert.NotNull((await AnswerAsync(t, "human", await AskAsync(t, thread: "perm-dev-1"))).InPlaceOf);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_question_of_a_permission_request_is_refused_with_the_right_command(bool closed)
    {
        var t = await PermissionScenario.TeamAsync();
        var permission = await PermissionScenario.AskAsync(t);
        var question = Assert.Single(await PermissionScenario.InboxAsync(t, "tl"));
        if (closed)
        {
            await PermissionScenario.AnswerAsync(t, "tl", permission.Id, PermissionVerdict.Deny);
        }

        var error = await RefusedAsync(t, "human", question, ErrorCodes.ValidationError);

        Assert.Equal(permission.Id, error.Details!["permissionId"]!.ToString());
        Assert.Contains($"team permission approve {permission.Id}", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(await ClosedAsync(t), c => c.Id == question.Id);
    }

    [Fact]
    public async Task The_leads_question_is_acknowledged_once_for_them()
    {
        var t = await PermissionScenario.TeamAsync();
        var permission = await PermissionScenario.AskAsync(t);
        var question = Assert.Single(await PermissionScenario.InboxAsync(t, "tl"));

        // From the lead to the undo window, then to allowed: two changes after the leads can no longer answer.
        await PermissionScenario.AnswerAsync(t, "tl", permission.Id, PermissionVerdict.Approve);
        t.H.Time.Advance(TimeSpan.FromSeconds(20));
        await PermissionScenario.PollAsync(t, permission.Id);
        t.H.Time.Advance(TimeSpan.FromSeconds(20));
        Assert.Equal(PermissionState.Allowed, (await PermissionScenario.PollAsync(t, permission.Id)).State);

        var acks = (await t.Core.Events.ListAsync(t.ProjectId, null, 1000)).Where(e => e.Kind == EventKinds.MessageAcked && e.SubjectId == question.Id);
        Assert.Equal(2, acks.Count()); // one for each lead of the team
    }

    [Theory]
    [InlineData("architect")]
    [InlineData("dev-2")]
    [InlineData("human")]
    public async Task The_first_answer_closes_the_question_for_the_boards(string by)
    {
        var t = await TeamAsync();
        var question = await AskAsync(t);

        await AnswerAsync(t, by, question);
        await AnswerAsync(t, "dev-2", question);

        Assert.Equal([(question.Id, "answered")], await ClosedAsync(t));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_expiry_closes_the_question_once_also_with_a_late_answer(bool answeredFirst)
    {
        var t = await TeamAsync();
        var question = await AskAsync(t, expiresIn: TimeSpan.FromMinutes(5));
        t.H.Time.Advance(TimeSpan.FromMinutes(5));

        foreach (var answer in new[] { answeredFirst, !answeredFirst })
        {
            if (answer)
            {
                await AnswerAsync(t, "architect", question);
            }
            else
            {
                Assert.Equal(1, await t.Core.Questions.AnnounceExpiredAsync());
            }
        }

        Assert.Equal(0, await t.Core.Questions.AnnounceExpiredAsync());
        Assert.Equal([(question.Id, "expired")], await ClosedAsync(t));
    }

    [Fact]
    public async Task An_old_question_expires_without_an_event()
    {
        var t = await TeamAsync();
        await AskAsync(t, expiresIn: TimeSpan.FromMinutes(5));
        t.H.Time.Advance(QuestionService.ListedFor + TimeSpan.FromTicks(1));

        Assert.Equal(0, await t.Core.Questions.AnnounceExpiredAsync());
    }

    [Fact]
    public async Task The_human_and_the_architect_at_once_leave_one_answer()
    {
        var t = await TeamAsync();
        var question = await AskAsync(t);

        var results = await Task.WhenAll(new[] { "human", "architect" }.Select(by => Record.ExceptionAsync(() => AnswerAsync(t, by, question)).AsTask()));

        Assert.Equal(ErrorCodes.AlreadyAnswered, Assert.IsType<TeamException>(Assert.Single(results, r => r is not null)).Code);
        Assert.Single(await t.Core.Messaging.GetThreadAsync(t["human"], question.Thread), m => m.Type == MessageType.Answer);
    }
}
