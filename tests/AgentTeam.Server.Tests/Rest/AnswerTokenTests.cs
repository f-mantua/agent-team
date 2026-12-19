using System.Net.Http.Headers;
using System.Net.Http.Json;
using AgentTeam.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace AgentTeam.Server.Tests.Rest;

/// <summary>
/// Answer tokens (007, contracts/rest-api.md Board access and Answer): a second token kind that can only answer
/// questions addressed to the human, from the board page of this server.
/// </summary>
public class AnswerTokenTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Board_access_with_answer_returns_an_answer_token_valid_eight_hours_by_default()
    {
        var clock = new FakeTimeProvider(Start);
        await using var app = await TestApp.StartAsync(time: clock);
        var init = await app.InitProjectAsync();

        var access = await CreateAccessAsync(app, init, answer: true);

        Assert.False(string.IsNullOrWhiteSpace(access.AnswerToken));
        Assert.NotEqual(access.Token, access.AnswerToken);
        Assert.Equal(Start.AddHours(8), access.AnswerExpiresAt);
        Assert.Contains($"#token={access.Token}&answer={access.AnswerToken}", access.Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Board_access_without_answer_has_no_answer_token()
    {
        await using var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();

        var plain = await CreateAccessAsync(app, init, answer: false);
        var empty = await (await app.ClientWithToken(init.HumanToken).PostAsync(Api.P(Routes.BoardAccess, init.Project.Id), null))
            .ReadAsync<BoardAccessDto>();

        foreach (var access in new[] { plain, empty })
        {
            Assert.Null(access.AnswerToken);
            Assert.Null(access.AnswerExpiresAt);
            Assert.DoesNotContain("answer=", access.Url, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(24)]
    [InlineData(168)]
    public async Task The_answer_token_lasts_the_requested_hours(int hours)
    {
        var clock = new FakeTimeProvider(Start);
        await using var app = await TestApp.StartAsync(time: clock);
        var init = await app.InitProjectAsync();

        var access = await CreateAccessAsync(app, init, answer: true, hours);

        Assert.Equal(Start.AddHours(hours), access.AnswerExpiresAt);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(169)]
    public async Task Answer_hours_outside_1_to_168_are_refused(int hours)
    {
        await using var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();

        var res = await app.ClientWithToken(init.HumanToken).PostJsonAsync(Api.P(Routes.BoardAccess, init.Project.Id),
            new BoardAccessRequest { Answer = true, AnswerHours = hours });

        var error = await HttpAssert.ErrorAsync(res, 400, ErrorCodes.ValidationError);
        Assert.Equal("answerHours", error.Details?["field"]?.ToString());
    }

    [Fact]
    public async Task Only_the_human_gets_an_answer_token()
    {
        await using var app = await TestApp.StartAsync();
        var pid = (await app.InitProjectAsync()).Project.Id;
        var (lead, _) = await app.JoinAsync(pid, "tl", role: "lead");

        var res = await lead.PostJsonAsync(Api.P(Routes.BoardAccess, pid), new BoardAccessRequest { Answer = true });

        await HttpAssert.ErrorAsync(res, 403, ErrorCodes.HumanOnly);
    }

    [Fact]
    public async Task The_answer_token_answers_a_question_to_the_human()
    {
        await using var app = await TestApp.StartAsync();
        var (init, asker, question, answerClient) = await SetupAsync(app);

        var res = await Answer(answerClient, init.Project.Id, question.Id, "yes");

        Assert.Equal(201, (int)res.StatusCode);
        var answer = await res.ReadAsync<MessageDto>();
        Assert.Equal(MessageType.Answer, answer.Type);
        Assert.Equal("human", answer.From);
        Assert.Equal(question.Id, answer.ReplyTo);
        Assert.Equal("yes", answer.Body);
        var inbox = await asker.GetFromJsonAsync<List<MessageDto>>(Api.P(Routes.Inbox, init.Project.Id), TeamJson.Options);
        Assert.Contains(inbox!, m => m.Id == answer.Id);
    }

    [Fact]
    public async Task The_answer_token_is_refused_on_every_other_endpoint()
    {
        await using var app = await TestApp.StartAsync();
        var (init, _, _, answerClient) = await SetupAsync(app);
        var pid = init.Project.Id;

        var responses = new[]
        {
            await answerClient.GetAsync(Api.P(Routes.BoardView, pid)),
            await answerClient.GetAsync(Api.P(Routes.Me, pid)),
            await answerClient.GetAsync(Api.P(Routes.MessagesFeed, pid) + "?limit=5"),
            await answerClient.PostAsync(Api.P(Routes.BoardAccess, pid), null),
            await answerClient.PostJsonAsync(Api.P(Routes.Messages, pid), new { to = new[] { "dev-1" }, type = "info", body = "x" }),
            await answerClient.PostJsonAsync(Api.P(Routes.Tasks, pid), new { title = "sneaky" }),
        };

        foreach (var res in responses)
        {
            var error = await HttpAssert.ErrorAsync(res, 401, ErrorCodes.Unauthorized);
            Assert.Contains("answer", error.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task The_board_token_cannot_answer()
    {
        await using var app = await TestApp.StartAsync();
        var (init, _, question, _) = await SetupAsync(app);
        var access = await CreateAccessAsync(app, init, answer: false);
        var board = app.ClientWithToken(access.Token);

        var res = await Answer(board, init.Project.Id, question.Id, "yes");

        await HttpAssert.ErrorAsync(res, 401, ErrorCodes.Unauthorized);
    }

    [Fact]
    public async Task An_agent_never_gets_an_answer_token_and_answers_with_its_session_token_as_before()
    {
        await using var app = await TestApp.StartAsync();
        var pid = (await app.InitProjectAsync()).Project.Id;
        var (asker, _) = await app.JoinAsync(pid, "dev-1");
        var (helper, _) = await app.JoinAsync(pid, "dev-2");
        var question = await (await asker.PostJsonAsync(Api.P(Routes.Messages, pid),
            new SendMessageRequest { To = ["dev-2"], Type = MessageType.Question, Body = "which port?" })).ReadAsync<MessageDto>();

        var res = await helper.PostJsonAsync(Api.P(Routes.QuestionAnswer, pid, ("questionId", question.Id)), new AnswerRequest { Body = "5199" });

        Assert.Equal(201, (int)res.StatusCode);
        Assert.Equal("dev-2@default", (await res.ReadAsync<MessageDto>()).From);
    }

    [Fact]
    public async Task A_request_with_an_answer_token_must_carry_the_servers_origin()
    {
        await using var app = await TestApp.StartAsync();
        var (init, _, question, answerClient) = await SetupAsync(app);
        var url = Api.P(Routes.QuestionAnswer, init.Project.Id, ("questionId", question.Id));

        // No Origin at all.
        var noOrigin = app.ClientWithToken(answerClient.DefaultRequestHeaders.Authorization!.Parameter!);
        var none = await noOrigin.PostJsonAsync(url, new AnswerRequest { Body = "yes" });
        // Another origin (HostGuard refuses it first).
        using var other = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(new AnswerRequest { Body = "yes" }, options: TeamJson.Options) };
        other.Headers.Add("Origin", "http://evil.example");
        var foreign = await answerClient.SendAsync(other);

        await HttpAssert.ErrorAsync(none, 403, ErrorCodes.ForbiddenOrigin);
        await HttpAssert.ErrorAsync(foreign, 403, ErrorCodes.ForbiddenOrigin);
    }

    [Fact]
    public async Task A_request_with_an_answer_token_must_be_json()
    {
        await using var app = await TestApp.StartAsync();
        var (init, _, question, answerClient) = await SetupAsync(app);
        using var req = new HttpRequestMessage(HttpMethod.Post, Api.P(Routes.QuestionAnswer, init.Project.Id, ("questionId", question.Id)))
        {
            Content = new StringContent("""{"body":"yes"}""", System.Text.Encoding.UTF8, "text/plain"),
        };
        req.Headers.Add("Origin", "http://localhost");

        var res = await answerClient.SendAsync(req);

        await HttpAssert.ErrorAsync(res, 403, ErrorCodes.ForbiddenOrigin);
    }

    [Fact]
    public async Task The_answer_token_answers_only_questions_addressed_to_the_human()
    {
        await using var app = await TestApp.StartAsync();
        var (init, asker, _, answerClient) = await SetupAsync(app);
        var pid = init.Project.Id;
        await app.JoinAsync(pid, "dev-2");
        var other = await (await asker.PostJsonAsync(Api.P(Routes.Messages, pid),
            new SendMessageRequest { To = ["dev-2"], Type = MessageType.Question, Body = "private" })).ReadAsync<MessageDto>();

        var res = await Answer(answerClient, pid, other.Id, "yes");

        await HttpAssert.ErrorAsync(res, 403, ErrorCodes.HumanOnly);
    }

    [Fact]
    public async Task An_expired_answer_token_is_refused_and_removed()
    {
        var clock = new FakeTimeProvider(Start);
        await using var app = await TestApp.StartAsync(time: clock);
        var (init, _, question, answerClient) = await SetupAsync(app, clock: clock);
        clock.Advance(TimeSpan.FromHours(8) + TimeSpan.FromSeconds(1));

        var first = await Answer(answerClient, init.Project.Id, question.Id, "yes");
        var second = await Answer(answerClient, init.Project.Id, question.Id, "yes");

        var error = await HttpAssert.ErrorAsync(first, 401, ErrorCodes.Unauthorized);
        Assert.Contains("expired", error.Message, StringComparison.OrdinalIgnoreCase);
        // Removed, not just refused: it no longer exists (the second answer sees an unknown token).
        var again = await HttpAssert.ErrorAsync(second, 401, ErrorCodes.Unauthorized);
        Assert.DoesNotContain("expired", again.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_answer_token_works_until_the_last_moment_and_outlives_the_board_link_when_asked_to()
    {
        var clock = new FakeTimeProvider(Start);
        await using var app = await TestApp.StartAsync(time: clock);
        var (init, _, question, answerClient) = await SetupAsync(app, clock: clock, hours: 48);
        clock.Advance(TimeSpan.FromHours(30)); // the board link (24 h) is over, the answer token is not

        var res = await Answer(answerClient, init.Project.Id, question.Id, "yes");

        Assert.Equal(201, (int)res.StatusCode);
    }

    [Fact]
    public async Task Revoking_board_access_revokes_the_answer_tokens_too()
    {
        await using var app = await TestApp.StartAsync();
        var (init, _, question, answerClient) = await SetupAsync(app);
        var human = app.ClientWithToken(init.HumanToken);

        Assert.Equal(204, (int)(await human.DeleteAsync(Api.P(Routes.BoardAccess, init.Project.Id))).StatusCode);

        await HttpAssert.ErrorAsync(await Answer(answerClient, init.Project.Id, question.Id, "yes"), 401, ErrorCodes.Unauthorized);
        Assert.Equal("human", (await (await human.GetAsync(Api.P(Routes.Me, init.Project.Id))).ReadAsync<AgentDto>()).Name);
    }

    private static async Task<BoardAccessDto> CreateAccessAsync(TestApp app, InitProjectResponse init, bool answer, int? hours = null)
    {
        var res = await app.ClientWithToken(init.HumanToken).PostJsonAsync(Api.P(Routes.BoardAccess, init.Project.Id),
            new BoardAccessRequest { Answer = answer, AnswerHours = hours });
        Assert.Equal(201, (int)res.StatusCode);
        return await res.ReadAsync<BoardAccessDto>();
    }

    private static async Task<(InitProjectResponse Init, HttpClient Asker, MessageDto Question, HttpClient AnswerClient)> SetupAsync(
        TestApp app, FakeTimeProvider? clock = null, int? hours = null)
    {
        _ = clock;
        var init = await app.InitProjectAsync();
        var pid = init.Project.Id;
        var (asker, _) = await app.JoinAsync(pid, "dev-1");
        var question = await (await asker.PostJsonAsync(Api.P(Routes.Messages, pid),
            new SendMessageRequest { To = ["human"], Type = MessageType.Question, Body = "May I run the tests?" })).ReadAsync<MessageDto>();
        var access = await CreateAccessAsync(app, init, answer: true, hours);
        var client = app.ClientWithToken(access.AnswerToken!);
        client.DefaultRequestHeaders.Add("Origin", "http://localhost");
        return (init, asker, question, client);
    }

    private static Task<HttpResponseMessage> Answer(HttpClient client, string pid, string questionId, string body) =>
        client.PostJsonAsync(Api.P(Routes.QuestionAnswer, pid, ("questionId", questionId)), new AnswerRequest { Body = body });
}
