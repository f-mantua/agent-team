using System.Net.Http.Json;
using AgentTeam.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace AgentTeam.Server.Tests.Rest;

/// <summary>007 T013: GET questions/open, the question.closed event and the 10 s expiry sweep.</summary>
public class OpenQuestionsEndpointTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

    private static async Task<MessageDto> AskAsync(HttpClient agent, string pid, string thread = "perm-dev-1", DateTimeOffset? expiresAt = null,
        string to = "human") =>
        await (await agent.PostJsonAsync(Api.P(Routes.Messages, pid), new SendMessageRequest
        {
            To = [to],
            Type = MessageType.Question,
            Body = "may I run the tests?",
            Thread = thread,
            ExpiresAt = expiresAt,
        })).ReadAsync<MessageDto>();

    private static async Task<List<EventDto>> ClosedEventsAsync(HttpClient human, string pid) =>
        [.. (await human.GetFromJsonAsync<List<EventDto>>(Api.P(Routes.Events, pid) + "?limit=1000", TeamJson.Options))!
            .Where(e => e.Kind == EventKinds.QuestionClosed)];

    [Fact]
    public async Task The_human_and_the_board_link_list_open_questions_oldest_first_with_kind_and_expiry()
    {
        var clock = new FakeTimeProvider(Start);
        await using var app = await TestApp.StartAsync(time: clock);
        var init = await app.InitProjectAsync();
        var pid = init.Project.Id;
        var (dev, _) = await app.JoinAsync(pid, "dev-1");
        var expires = Start.AddMinutes(15);
        var permission = await AskAsync(dev, pid, "perm-dev-1", expires);
        var plain = await AskAsync(dev, pid, "design");
        await AskAsync(dev, pid, "elsewhere", to: "dev-1");
        var human = app.ClientWithToken(init.HumanToken);
        var access = await (await human.PostAsync(Api.P(Routes.BoardAccess, pid), null)).ReadAsync<BoardAccessDto>();

        foreach (var client in new[] { human, app.ClientWithToken(access.Token) })
        {
            var open = await (await client.GetAsync(Api.P(Routes.QuestionsOpen, pid))).ReadAsync<OpenQuestionsDto>();

            Assert.Equal([permission.Id, plain.Id], open.Questions.Select(q => q.Question.Id));
            Assert.Equal([OpenQuestionKind.Permission, OpenQuestionKind.Question], open.Questions.Select(q => q.Kind));
            Assert.Equal(expires, open.Questions[0].ExpiresAt);
            Assert.Null(open.Questions[1].ExpiresAt);
        }
    }

    [Fact]
    public async Task Agents_and_answer_links_cannot_list_open_questions()
    {
        await using var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();
        var pid = init.Project.Id;
        var (dev, _) = await app.JoinAsync(pid, "dev-1");
        var access = await (await app.ClientWithToken(init.HumanToken).PostJsonAsync(Api.P(Routes.BoardAccess, pid),
            new BoardAccessRequest { Answer = true })).ReadAsync<BoardAccessDto>();
        var answerClient = app.ClientWithToken(access.AnswerToken!);
        answerClient.DefaultRequestHeaders.Add("Origin", "http://localhost");

        await HttpAssert.ErrorAsync(await dev.GetAsync(Api.P(Routes.QuestionsOpen, pid)), 403, ErrorCodes.HumanOnly);
        await HttpAssert.ErrorAsync(await answerClient.GetAsync(Api.P(Routes.QuestionsOpen, pid)), 401, ErrorCodes.Unauthorized);
    }

    [Fact]
    public async Task An_answered_question_leaves_the_list_and_a_question_closed_event_says_why()
    {
        await using var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();
        var pid = init.Project.Id;
        var (dev, _) = await app.JoinAsync(pid, "dev-1");
        var human = app.ClientWithToken(init.HumanToken);
        var question = await AskAsync(dev, pid);
        var other = await AskAsync(dev, pid, "design");

        await human.PostJsonAsync(Api.P(Routes.QuestionAnswer, pid, ("questionId", question.Id)), new AnswerRequest { Body = "yes" });

        var open = await (await human.GetAsync(Api.P(Routes.QuestionsOpen, pid))).ReadAsync<OpenQuestionsDto>();
        Assert.Equal(other.Id, Assert.Single(open.Questions).Question.Id);
        var closed = Assert.Single(await ClosedEventsAsync(human, pid));
        Assert.Equal(question.Id, closed.SubjectId);
        Assert.Equal(question.Id, closed.Data!["questionId"]!.GetValue<string>());
        Assert.Equal("answered", closed.Data["state"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_askers_expiry_notice_closes_the_question_as_expired()
    {
        await using var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();
        var pid = init.Project.Id;
        var (dev, _) = await app.JoinAsync(pid, "dev-1");
        var human = app.ClientWithToken(init.HumanToken);
        var question = await AskAsync(dev, pid);

        await dev.PostJsonAsync(Api.P(Routes.Messages, pid), new SendMessageRequest
        {
            To = ["human"],
            Type = MessageType.Status,
            Body = ExpiryNotice.Body(question.Id),
            ReplyTo = question.Id,
            Thread = question.Thread,
        });

        Assert.Empty((await (await human.GetAsync(Api.P(Routes.QuestionsOpen, pid))).ReadAsync<OpenQuestionsDto>()).Questions);
        Assert.Equal("expired", Assert.Single(await ClosedEventsAsync(human, pid)).Data!["state"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_sweep_closes_an_expired_question_once()
    {
        var clock = new FakeTimeProvider(Start);
        await using var app = await TestApp.StartAsync(time: clock);
        var init = await app.InitProjectAsync();
        var pid = init.Project.Id;
        var (dev, _) = await app.JoinAsync(pid, "dev-1");
        var human = app.ClientWithToken(init.HumanToken);
        var question = await AskAsync(dev, pid, expiresAt: Start.AddSeconds(25));
        var forever = await AskAsync(dev, pid, "design");

        clock.Advance(TimeSpan.FromSeconds(10));
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Empty(await ClosedEventsAsync(human, pid)); // 20 s: not expired yet
        clock.Advance(TimeSpan.FromSeconds(10));
        var closed = await WaitForAsync(async () => await ClosedEventsAsync(human, pid), list => list.Count > 0);
        clock.Advance(TimeSpan.FromSeconds(10));
        clock.Advance(TimeSpan.FromSeconds(10));
        await Task.Delay(200, TestContext.Current.CancellationToken);

        var only = Assert.Single(await ClosedEventsAsync(human, pid));
        Assert.Equal(closed[0].Id, only.Id);
        Assert.Equal(question.Id, only.SubjectId);
        Assert.Equal("expired", only.Data!["state"]!.GetValue<string>());
        var open = await (await human.GetAsync(Api.P(Routes.QuestionsOpen, pid))).ReadAsync<OpenQuestionsDto>();
        Assert.Equal(forever.Id, Assert.Single(open.Questions).Question.Id);
    }

    private static async Task<T> WaitForAsync<T>(Func<Task<T>> read, Func<T, bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            var value = await read();
            if (done(value) || DateTime.UtcNow > deadline)
            {
                return value;
            }
            await Task.Delay(25, TestContext.Current.CancellationToken);
        }
    }
}
