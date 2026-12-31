using System.Net.Http.Json;
using System.Text.Json;
using AgentTeam.Contracts;
using AgentTeam.Server.Tests.Mcp;

namespace AgentTeam.Server.Tests.Rest;

/// <summary>
/// Questions between agents over REST (specs/012-answer-for-agent/contracts/answer-in-place.md): which credential lists and
/// answers them, and what a client of protocol 2.1 sees.
/// </summary>
public class AnswerInPlaceEndpointTests
{
    private sealed record Team(TestApp App, string Pid, HttpClient Human, HttpClient Dev, HttpClient Lead, BoardAccessDto Links) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => App.DisposeAsync();

        /// <summary>The board page with this token.</summary>
        public HttpClient Page(string token)
        {
            var client = App.ClientWithToken(token);
            client.DefaultRequestHeaders.Add("Origin", "http://localhost");
            return client;
        }

        public async Task<string> AskAsync(params string[] to) => (await (await Dev.PostJsonAsync(Api.P(Routes.Messages, Pid),
            new SendMessageRequest { To = to, Type = MessageType.Question, Body = "which port?" })).ReadAsync<MessageDto>()).Id;

        /// <summary>The question that asks the lead for a permission.</summary>
        public async Task<string> AskPermissionAsync()
        {
            (await Lead.PutAsJsonAsync(Api.P(Routes.MeStatus, Pid), new SetStatusRequest(AgentStatus.Busy), TeamJson.Options)).EnsureSuccessStatusCode();
            (await Dev.PostJsonAsync(Api.P(Routes.Permissions, Pid), new CreatePermissionRequest
            {
                Tool = "Bash",
                Request = "make tools",
                Route = PermissionRoute.Lead,
                Reason = "not in the rules",
            })).EnsureSuccessStatusCode();
            var inbox = await Lead.GetFromJsonAsync<List<MessageDto>>(Api.P(Routes.Inbox, Pid), TeamJson.Options);
            return Assert.Single(inbox!, m => m.Thread == "perm-dev-1").Id;
        }

        public Task<HttpResponseMessage> AnswerAsync(HttpClient by, string questionId) =>
            by.PostJsonAsync(Api.P(Routes.QuestionAnswer, Pid, ("questionId", questionId)), new AnswerRequest { Body = "5199" });
    }

    private static async Task<Team> StartAsync()
    {
        var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();
        var pid = init.Project.Id;
        var human = app.ClientWithToken(init.HumanToken);
        var (dev, _) = await app.JoinAsync(pid, "dev-1");
        var (lead, _) = await app.JoinAsync(pid, "architect", role: "lead");
        var links = await (await human.PostJsonAsync(Api.P(Routes.BoardAccess, pid), new BoardAccessRequest { Answer = true, Write = true }))
            .ReadAsync<BoardAccessDto>();
        return new Team(app, pid, human, dev, lead, links);
    }

    [Fact]
    public async Task A_write_link_answers_a_question_between_agents_and_nothing_else()
    {
        await using var t = await StartAsync();
        var write = t.Page(t.Links.WriteToken!);

        var answer = await (await t.AnswerAsync(write, await t.AskAsync("architect"))).ReadAsync<MessageDto>();

        Assert.Equal("human", answer.From);
        Assert.Equal(["architect@default"], answer.InPlaceOf!);
        foreach (var other in new[] { await t.AskAsync("human"), await t.AskAsync("human", "architect"), await t.AskPermissionAsync() })
        {
            await HttpAssert.ErrorAsync(await t.AnswerAsync(write, other), 403, ErrorCodes.HumanOnly);
        }
    }

    [Fact]
    public async Task A_write_link_answers_only_from_the_page()
    {
        await using var t = await StartAsync();
        var question = await t.AskAsync("architect");

        await HttpAssert.ErrorAsync(await t.AnswerAsync(t.App.ClientWithToken(t.Links.WriteToken!), question), 403, ErrorCodes.ForbiddenOrigin);
        var text = await t.Page(t.Links.WriteToken!).PostAsync(Api.P(Routes.QuestionAnswer, t.Pid, ("questionId", question)),
            new StringContent("""{"body":"5199"}""", System.Text.Encoding.UTF8, "text/plain"), TestContext.Current.CancellationToken);
        await HttpAssert.ErrorAsync(text, 403, ErrorCodes.ForbiddenOrigin);
    }

    [Fact]
    public async Task Read_and_answer_links_do_not_answer_between_agents()
    {
        await using var t = await StartAsync();
        var question = await t.AskAsync("architect");

        await HttpAssert.ErrorAsync(await t.AnswerAsync(t.Page(t.Links.Token), question), 401, ErrorCodes.Unauthorized);
        await HttpAssert.ErrorAsync(await t.AnswerAsync(t.Page(t.Links.AnswerToken!), question), 403, ErrorCodes.HumanOnly);
    }

    [Fact]
    public async Task The_late_recipient_reads_the_humans_answer_in_the_refusal()
    {
        await using var t = await StartAsync();
        var question = await t.AskAsync("architect");
        (await t.AnswerAsync(t.Human, question)).EnsureSuccessStatusCode();

        var error = await HttpAssert.ErrorAsync(await t.AnswerAsync(t.Lead, question), 409, ErrorCodes.AlreadyAnswered);

        Assert.Equal(("human", "5199"), (error.Details!["answeredBy"]!.ToString(), error.Details["answer"]!.ToString()));
    }

    [Fact]
    public async Task Questions_between_agents_are_listed_apart()
    {
        await using var t = await StartAsync();
        var toHuman = await t.AskAsync("human");
        var between = await t.AskAsync("architect");
        await t.AskPermissionAsync();

        foreach (var client in new[] { t.Human, t.App.ClientWithToken(t.Links.Token) })
        {
            var open = await client.GetFromJsonAsync<OpenQuestionsDto>(Api.P(Routes.QuestionsOpen, t.Pid), TeamJson.Options);

            Assert.Equal([toHuman], open!.Questions.Select(q => q.Question.Id));
            var listed = Assert.Single(open.BetweenAgents!.Questions);
            Assert.Equal((between, "dev-1@default", "which port?", 0),
                (listed.Question.Id, listed.Question.From, listed.Question.Body, open.BetweenAgents.OlderHidden));
            Assert.Equal([new QuestionRecipientDto("architect@default", AgentStatus.Busy, false)], listed.Recipients);
        }
    }

    [Fact]
    public async Task An_answered_question_leaves_the_list_and_a_recipient_that_left_is_marked()
    {
        await using var t = await StartAsync();
        var answered = await t.AskAsync("architect");
        await t.AskAsync("architect");
        (await t.AnswerAsync(t.Human, answered)).EnsureSuccessStatusCode();
        (await t.Lead.PostAsync(Api.P(Routes.MeLeave, t.Pid), null, TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();

        var open = await t.Human.GetFromJsonAsync<OpenQuestionsDto>(Api.P(Routes.QuestionsOpen, t.Pid), TeamJson.Options);

        var recipient = Assert.Single(Assert.Single(open!.BetweenAgents!.Questions).Recipients);
        Assert.Equal((AgentStatus.Offline, true), (recipient.Status, recipient.Left));
    }

    [Fact]
    public async Task A_runner_asks_for_its_agents_notices_and_acknowledges_them()
    {
        await using var t = await StartAsync();
        var question = await t.AskAsync("architect");
        (await t.AnswerAsync(t.Human, question)).EnsureSuccessStatusCode();
        Task<List<MessageDto>?> NoticesAsync(HttpClient by) => by.GetFromJsonAsync<List<MessageDto>>(Api.P(Routes.MessageNotices, t.Pid), TeamJson.Options);

        var notice = Assert.Single((await NoticesAsync(t.Lead))!);

        Assert.Equal((MessageType.Info, "human", question), (notice.Type, notice.From, notice.ReplyTo));
        Assert.Empty((await t.Lead.GetFromJsonAsync<List<MessageDto>>(Api.P(Routes.Inbox, t.Pid) + "?managed=true", TeamJson.Options))!);
        Assert.Single((await NoticesAsync(t.Lead))!);
        Assert.Empty((await NoticesAsync(t.Dev))!);
        (await t.Lead.PostJsonAsync(Api.P(Routes.MessagesAck, t.Pid), new AckRequest([notice.Id]))).EnsureSuccessStatusCode();
        Assert.Empty((await NoticesAsync(t.Lead))!);
        await HttpAssert.ErrorAsync(await t.App.ClientWithToken("unknown").GetAsync(Api.P(Routes.MessageNotices, t.Pid),
            TestContext.Current.CancellationToken), 401, ErrorCodes.Unauthorized);
    }

    [Fact]
    public async Task An_agent_without_a_runner_reads_a_notice_once()
    {
        await using var t = await StartAsync();
        await using var mcp = await t.App.ConnectMcpAsync(t.Pid);
        await mcp.JoinMcpAsync("tester");
        (await t.AnswerAsync(t.Human, await t.AskAsync("tester"))).EnsureSuccessStatusCode();

        var notice = Assert.Single((await mcp.CallAsync(McpToolNames.ReadInbox)).Ok<List<MessageDto>>());

        Assert.Equal(["tester@default"], notice.InPlaceOf!);
        Assert.Empty((await mcp.CallAsync(McpToolNames.ReadInbox)).Ok<List<MessageDto>>());
    }

    /// <summary>What a client released before protocol 2.2 reads: keep it as it is.</summary>
    private sealed record Message21(string Id, string From, MessageType Type, string Body);

    private sealed record Open21(List<JsonElement> Questions);

    [Fact]
    public async Task An_older_client_reads_the_answer_and_the_same_questions_for_the_human()
    {
        await using var t = await StartAsync();
        await t.AskAsync("architect");
        var answered = await t.AskAsync("architect");
        (await t.AnswerAsync(t.Human, answered)).EnsureSuccessStatusCode();

        var inbox = Api.P(Routes.Inbox, t.Pid);
        Assert.Contains("\"inPlaceOf\":[\"architect@default\"]", await t.Dev.GetStringAsync(inbox, TestContext.Current.CancellationToken), StringComparison.Ordinal);
        var message = Assert.Single((await t.Dev.GetFromJsonAsync<List<Message21>>(inbox, TeamJson.Options))!);
        Assert.Equal(("human", MessageType.Answer, "5199"), (message.From, message.Type, message.Body));
        var notice = Assert.Single((await t.Lead.GetFromJsonAsync<List<Message21>>(inbox, TeamJson.Options))!, m => m.Type == MessageType.Info);
        Assert.StartsWith("The human answered in your place. Nothing to do.", notice.Body, StringComparison.Ordinal);
        Assert.Empty((await t.Human.GetFromJsonAsync<Open21>(Api.P(Routes.QuestionsOpen, t.Pid), TeamJson.Options))!.Questions);
    }
}
