using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Tests.RepositoryContracts;

/// <summary>Which questions every store reports as open or expired: to the human (007) and between agents (012).</summary>
public abstract class QuestionStoreContractTests : StoreContractBase
{
    private static readonly DateTimeOffset Now = T0.AddHours(1);

    /// <summary>Questions between agents sent before this moment are only counted.</summary>
    private static readonly DateTimeOffset Since = T0.AddDays(-7);

    private Message Question(string projectId, string from = "dev-1@default", string to = "human", DateTimeOffset? expiresAt = null,
        string thread = "perm-dev-1") =>
        NewMessage(projectId, from, to.Split(','), thread) with { Type = MessageType.Question, ExpiresAt = expiresAt };

    private Message Between(string projectId, string to = "tester", DateTimeOffset? expiresAt = null) =>
        Question(projectId, to: to, expiresAt: expiresAt, thread: "design");

    private Message Reply(Message question, MessageType type, string from, string? body = null) =>
        NewMessage(question.ProjectId, from, [question.From.Split('@')[0]], question.Thread, replyTo: question.Id)
            with { Type = type, Body = body ?? "reply" };

    private Permission PermissionAsking(Message question, DateTimeOffset? closedAt = null) =>
        new(question.ProjectId, Id(), "dev-1", "default", "Bash", "make", null, "why", null, PermissionState.Lead, 1, 10, 1, "run", T0)
        {
            LeadQuestionId = question.Id,
            ClosedAt = closedAt,
        };

    private static Task InsertAsync(ITeamStore store, params Message[] messages) => store.WriteAsync(async s =>
    {
        foreach (var m in messages)
        {
            await s.Messages.InsertAsync(m);
        }
        return 0;
    });

    private static async Task<IReadOnlyList<string>> OpenToHumanAsync(ITeamStore store, string projectId) =>
        [.. (await store.ReadAsync(s => s.Questions.OpenToHumanAsync(projectId, Now))).Select(m => m.Id)];

    private static async Task<(IReadOnlyList<string> Ids, int Older)> OpenBetweenAsync(ITeamStore store, string projectId)
    {
        var (questions, older) = await store.ReadAsync(s => s.Questions.OpenBetweenAgentsAsync(projectId, Now, Since));
        return ([.. questions.Select(m => m.Id)], older);
    }

    private static async Task<IEnumerable<string>> ExpiredAsync(ITeamStore store) =>
        (await store.ReadAsync(s => s.Questions.ExpiredToAnnounceAsync(Now, Since))).Select(m => m.Id).Order(StringComparer.Ordinal);

    [Fact]
    public async Task Messages_keep_expiresAt_and_inPlaceOf_when_stored_and_read()
    {
        var (store, a, _) = await TwoProjectsAsync();
        var question = Question(a.Id, expiresAt: T0.AddMinutes(30));
        var answer = Reply(question, MessageType.Answer, "human") with { InPlaceOf = ["tester", "lead"] };
        await InsertAsync(store, question, answer);

        var storedQuestion = (await store.ReadAsync(s => s.Messages.GetAsync(a.Id, question.Id)))!;
        var storedAnswer = (await store.ReadAsync(s => s.Messages.GetAsync(a.Id, answer.Id)))!;
        Assert.Equal((T0.AddMinutes(30), null), (storedQuestion.ExpiresAt, storedQuestion.InPlaceOf));
        Assert.Null(storedAnswer.ExpiresAt);
        Assert.Equal(["tester", "lead"], storedAnswer.InPlaceOf!);
    }

    [Fact]
    public async Task A_notice_of_an_answer_in_place_is_not_counted_as_unread()
    {
        var (store, a, b) = await TwoProjectsAsync();
        var question = Between(a.Id);
        var notice = NewMessage(a.Id, "human", ["tester"], question.Thread, replyTo: question.Id) with { InPlaceOf = ["tester"], NoWake = true };
        var quietInfo = NewMessage(a.Id, "human", ["tester"]) with { NoWake = true };
        await InsertAsync(store, question, notice, quietInfo, NewMessage(b.Id, "human", ["tester"]));

        Assert.Equal(2, await store.ReadAsync(s => s.Messages.CountUnackedAsync(a.Id, "tester")));
        Assert.Equal([KeyValuePair.Create("tester", 2)], await store.ReadAsync(s => s.Messages.CountUnackedByAgentAsync(a.Id)));
    }

    [Fact]
    public async Task Open_questions_are_the_questions_to_human_nobody_closed_oldest_first()
    {
        var (store, a, b) = await TwoProjectsAsync();
        var first = Question(a.Id);
        var second = Question(a.Id, from: "tester@default", thread: "perm-tester");
        var otherProject = Question(b.Id);
        await InsertAsync(store, first, Between(a.Id), NewMessage(a.Id, "dev-1@default", ["human"]), second, otherProject);

        Assert.Equal([first.Id, second.Id], await OpenToHumanAsync(store, a.Id));
        Assert.Equal([otherProject.Id], await OpenToHumanAsync(store, b.Id));
    }

    [Fact]
    public async Task An_answer_from_human_closes_a_question_but_an_answer_from_an_agent_does_not()
    {
        var (store, a, _) = await TwoProjectsAsync();
        var byHuman = Question(a.Id);
        var byAgent = Question(a.Id);
        await InsertAsync(store, byHuman, byAgent, Reply(byHuman, MessageType.Answer, "human"), Reply(byAgent, MessageType.Answer, "tester@default"));

        Assert.Equal([byAgent.Id], await OpenToHumanAsync(store, a.Id));
    }

    [Fact]
    public async Task An_expiry_notice_from_the_asker_closes_a_question_but_another_status_does_not()
    {
        var (store, a, _) = await TwoProjectsAsync();
        var expired = Question(a.Id);
        var chatter = Question(a.Id);
        var forged = Question(a.Id);
        await InsertAsync(store, expired, chatter, forged,
            Reply(expired, MessageType.Status, "dev-1@default", $"permission question {expired.Id} expired: denied"),
            Reply(chatter, MessageType.Status, "dev-1@default", "still working on it"),
            Reply(forged, MessageType.Status, "tester@default", $"permission question {forged.Id} expired: denied"));

        Assert.Equal([chatter.Id, forged.Id], await OpenToHumanAsync(store, a.Id));
    }

    [Theory]
    [InlineData("human")]
    [InlineData("tester")]
    public async Task A_question_whose_expiresAt_has_passed_is_not_open(string to)
    {
        var (store, a, _) = await TwoProjectsAsync();
        var future = Question(a.Id, to: to, expiresAt: Now.AddSeconds(1));
        var never = Question(a.Id, to: to);
        await InsertAsync(store, Question(a.Id, to: to, expiresAt: Now.AddSeconds(-1)), Question(a.Id, to: to, expiresAt: Now), future, never);

        Assert.Equal([future.Id, never.Id], to == "human" ? await OpenToHumanAsync(store, a.Id) : (await OpenBetweenAsync(store, a.Id)).Ids);
    }

    [Fact]
    public async Task Questions_between_agents_are_listed_oldest_first_for_their_project()
    {
        var (store, a, b) = await TwoProjectsAsync();
        var first = Between(a.Id);
        // Any agent can name a thread like a permission's: only the stored request makes a permission request.
        var second = Between(a.Id, to: "tester,lead") with { Thread = "perm-dev-1" };
        var otherProject = Between(b.Id);
        await InsertAsync(store, first, NewMessage(a.Id, "dev-1@default", ["tester"]), second, otherProject,
            Question(a.Id), Question(a.Id, to: "tester,human"), Question(a.Id, from: "human", to: "tester"));

        Assert.Equal([first.Id, second.Id], (await OpenBetweenAsync(store, a.Id)).Ids);
        Assert.Equal([otherProject.Id], (await OpenBetweenAsync(store, b.Id)).Ids);
    }

    [Fact]
    public async Task An_answer_from_anyone_and_any_reply_of_a_recipient_take_a_question_between_agents_off_the_list()
    {
        var (store, a, _) = await TwoProjectsAsync();
        var byRecipient = Between(a.Id);
        var byHuman = Between(a.Id);
        var byAnother = Between(a.Id);
        var replied = Between(a.Id, to: "lead,tester");
        var askerAdds = Between(a.Id);
        var anotherComments = Between(a.Id);
        await InsertAsync(store, byRecipient, byHuman, byAnother, replied, askerAdds, anotherComments,
            Reply(byRecipient, MessageType.Answer, "tester@default"), Reply(byHuman, MessageType.Answer, "human"),
            Reply(byAnother, MessageType.Answer, "dev-2@default"), Reply(replied, MessageType.Info, "tester@default"),
            Reply(askerAdds, MessageType.Info, "dev-1@default"), Reply(anotherComments, MessageType.Info, "tester-2@default"));

        Assert.Equal([askerAdds.Id, anotherComments.Id], (await OpenBetweenAsync(store, a.Id)).Ids);
    }

    [Fact]
    public async Task Older_questions_between_agents_are_only_counted()
    {
        var (store, a, _) = await TwoProjectsAsync();
        var justInside = Between(a.Id) with { CreatedAt = Since };
        var older = Between(a.Id) with { CreatedAt = Since.AddTicks(-1) };
        var olderAnswered = Between(a.Id) with { CreatedAt = Since.AddDays(-1) };
        await InsertAsync(store, older, olderAnswered, justInside, Reply(olderAnswered, MessageType.Answer, "tester@default"));

        var (ids, count) = await OpenBetweenAsync(store, a.Id);

        Assert.Equal([justInside.Id], ids);
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task The_question_of_a_permission_request_is_never_a_question_between_agents()
    {
        var (store, a, _) = await TwoProjectsAsync();
        var open = Between(a.Id, expiresAt: Now.AddMinutes(1));
        var closed = Between(a.Id, expiresAt: Now.AddMinutes(1));
        var expired = Between(a.Id, expiresAt: Now.AddMinutes(-1));
        var ordinary = Between(a.Id);
        await InsertAsync(store, open, closed, expired, ordinary);
        var permission = PermissionAsking(open);
        await store.WriteAsync(async s =>
        {
            await s.Permissions.InsertAsync(permission);
            await s.Permissions.InsertAsync(PermissionAsking(closed, closedAt: T0));
            await s.Permissions.InsertAsync(PermissionAsking(expired, closedAt: T0));
            return 0;
        });

        Assert.Equal([ordinary.Id], (await OpenBetweenAsync(store, a.Id)).Ids);
        Assert.Empty(await ExpiredAsync(store));
        Assert.Equal(permission.Id, (await store.ReadAsync(s => s.Permissions.FindByLeadQuestionAsync(a.Id, open.Id)))!.Id);
        Assert.Null(await store.ReadAsync(s => s.Permissions.FindByLeadQuestionAsync(a.Id, ordinary.Id)));
    }

    [Fact]
    public async Task Expired_questions_to_announce_are_those_past_expiresAt_nobody_closed_and_no_event_told_about()
    {
        var (store, a, b) = await TwoProjectsAsync();
        var past = Question(a.Id, expiresAt: Now.AddSeconds(-1));
        var exactly = Question(a.Id, expiresAt: Now);
        var answered = Question(a.Id, expiresAt: Now.AddMinutes(-5));
        var noticed = Question(a.Id, expiresAt: Now.AddMinutes(-5));
        var announced = Question(a.Id, expiresAt: Now.AddMinutes(-5));
        var otherProject = Question(b.Id, expiresAt: Now.AddMinutes(-5));
        await InsertAsync(store, past, exactly, Question(a.Id, expiresAt: Now.AddSeconds(1)), Question(a.Id), answered, noticed, announced, otherProject,
            Reply(answered, MessageType.Answer, "human", "yes"),
            Reply(noticed, MessageType.Status, "dev-1@default", $"permission question {noticed.Id} expired: denied"));
        await store.WriteAsync(async s =>
        {
            await s.Events.InsertAsync(new TeamEvent(Id(), a.Id, T0, "system", EventKinds.QuestionClosed, announced.Id,
                """{"questionId":"x","state":"expired"}"""));
            return 0;
        });

        Assert.Equal(new[] { past.Id, exactly.Id, otherProject.Id }.Order(StringComparer.Ordinal), await ExpiredAsync(store));
    }

    [Fact]
    public async Task A_question_between_agents_expires_unless_it_was_answered_in_time_or_is_old()
    {
        var (store, a, _) = await TwoProjectsAsync();
        var expires = Now.AddMinutes(-5);
        var silent = Between(a.Id, expiresAt: expires);
        var answered = Between(a.Id, expiresAt: expires);
        var answeredLate = Between(a.Id, expiresAt: expires);
        await InsertAsync(store, silent, answered, answeredLate, Between(a.Id, expiresAt: expires) with { CreatedAt = Since.AddTicks(-1) },
            Reply(answered, MessageType.Answer, "tester@default"),
            Reply(answeredLate, MessageType.Answer, "tester@default") with { CreatedAt = expires });

        Assert.Equal([silent.Id, answeredLate.Id], await ExpiredAsync(store));
    }
}
