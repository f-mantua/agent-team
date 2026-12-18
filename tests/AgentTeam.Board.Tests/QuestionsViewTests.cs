using System.Text.RegularExpressions;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace AgentTeam.Board.Tests;

/// <summary>
/// 007 US1 UI (T017): the Questions view (contracts/board-ui.md). The server side (open questions, answer token,
/// at-most-once) is be-dev's T-33; here `GET /questions/open` and the answer endpoint are the <see cref="QuestionStub"/>,
/// so these tests pin what the page sends and shows. The real round trip is T016 / quickstart Q1.
/// </summary>
public sealed class QuestionsViewTests(BoardFixture board) : IClassFixture<BoardFixture>
{
    private const string AnswerToken = "ans-token_123";

    private static ILocator Row(IPage page, string id) => page.GetByTestId($"question-{id}");

    /// <summary>Opens the Questions view; `withAnswerToken` adds `&answer=` to the link like `team board --web --answer`.</summary>
    private async Task<(IPage Page, BoardProject Project)> OpenAsync(QuestionStub stub, bool withAnswerToken = true, string name = "q-view")
    {
        var project = await board.SeedProjectAsync(name + Guid.NewGuid().ToString("N")[..6]);
        var page = await board.NewPageAsync();
        await stub.InstallAsync(page);
        await page.GotoAsync(project.AccessUrl + (withAnswerToken ? "&answer=" + AnswerToken : ""));
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");
        await page.GetByTestId("nav-questions").ClickAsync();
        return (page, project);
    }

    [Fact]
    public async Task Rows_show_asker_age_thread_text_and_a_countdown_for_permissions_red_under_two_minutes()
    {
        var stub = new QuestionStub();
        stub.Set(
            QuestionStub.Question("qa", "dev-1", "Bash: npm test --all", permission: true, expiresAt: DateTimeOffset.UtcNow.AddSeconds(90),
                createdAt: DateTimeOffset.UtcNow.AddMinutes(-5), thread: "build-1"),
            QuestionStub.Question("qb", "qa-1", "Which database should the tests use?", permission: false, createdAt: DateTimeOffset.UtcNow.AddHours(-2)),
            QuestionStub.Question("qc", "dev-2", "Edit: src/app.ts", permission: true, expiresAt: DateTimeOffset.UtcNow.AddMinutes(20)));
        var (page, _) = await OpenAsync(stub);

        var first = Row(page, "qa");
        await Expect(first.GetByTestId("q-asker")).ToHaveTextAsync("dev-1");
        await Expect(first.GetByTestId("q-age")).ToHaveTextAsync("5m");
        await Expect(first.GetByTestId("q-thread")).ToHaveTextAsync("build-1");
        await Expect(first.GetByTestId("q-text")).ToHaveTextAsync("Bash: npm test --all");
        await Expect(first.GetByTestId("q-expiry")).ToHaveTextAsync(new Regex(@"^1m( \d+s)?$")); // "1m 29s": minutes and seconds under 10 minutes
        await Expect(first.GetByTestId("q-expiry")).ToHaveClassAsync(new Regex("urgent"));
        await Expect(Row(page, "qc").GetByTestId("q-expiry")).Not.ToHaveClassAsync(new Regex("urgent"));
        await Expect(Row(page, "qb").GetByTestId("q-age")).ToHaveTextAsync("2h");
        await Expect(Row(page, "qb").GetByTestId("q-expiry")).ToHaveCountAsync(0); // only permissions expire
        await Expect(page.GetByTestId("questions").Locator("[data-testid^='question-']")).ToHaveCountAsync(3);
        await Expect(page.GetByTestId("questions-empty")).ToBeHiddenAsync();
    }

    [Fact]
    public async Task No_open_question_shows_the_empty_text()
    {
        var (page, _) = await OpenAsync(new QuestionStub());

        await Expect(page.GetByTestId("questions-empty")).ToHaveTextAsync("No open questions");
        await Expect(page.GetByTestId("nav-questions-count")).ToBeHiddenAsync();
    }

    [Fact]
    public async Task A_link_without_an_answer_token_is_read_only_with_the_terminal_command_and_a_banner()
    {
        var stub = new QuestionStub();
        stub.Set(QuestionStub.Question("q1", permission: true), QuestionStub.Question("q2", permission: false, body: "Which port?"));
        var (page, _) = await OpenAsync(stub, withAnswerToken: false);

        await Expect(page.GetByTestId("questions-readonly")).ToContainTextAsync("team board --web --answer");
        await Expect(Row(page, "q1").GetByTestId("q-command")).ToHaveTextAsync("team answer q1 yes|no");
        await Expect(Row(page, "q2").GetByTestId("q-command")).ToHaveTextAsync("team answer q2 \"<your answer>\"");
        await Expect(Row(page, "q1").GetByTestId("q-yes")).ToHaveCountAsync(0);
        await Expect(Row(page, "q2").GetByTestId("q-input")).ToHaveCountAsync(0);
        await Row(page, "q1").GetByTestId("q-copy").ClickAsync();
        await Expect(Row(page, "q1").GetByTestId("q-copy")).ToHaveTextAsync("Copied");
        Assert.Empty(stub.Answers);
    }

    [Fact]
    public async Task With_an_answer_token_there_is_no_banner_and_the_token_is_kept_out_of_the_address()
    {
        var stub = new QuestionStub();
        stub.Set(QuestionStub.Question("q1"));
        var (page, project) = await OpenAsync(stub);

        await Expect(page.GetByTestId("questions-readonly")).ToBeHiddenAsync();
        await Expect(Row(page, "q1").GetByTestId("q-yes")).ToBeVisibleAsync();
        Assert.DoesNotContain(AnswerToken, page.Url, StringComparison.Ordinal);
        Assert.DoesNotContain(project.BoardToken, page.Url, StringComparison.Ordinal);
        Assert.DoesNotContain("#", page.Url, StringComparison.Ordinal);
        Assert.Equal(AnswerToken, await page.EvaluateAsync<string>($"sessionStorage.getItem('agent-team.answer-token.{project.Id}')"));
        await page.ReloadAsync(); // the tab keeps both tokens
        await Expect(Row(page, "q1").GetByTestId("q-yes")).ToBeVisibleAsync();
    }

    [Theory]
    [InlineData("q-yes", "yes")]
    [InlineData("q-no", "no")]
    public async Task A_permission_is_answered_with_yes_or_no_by_the_answer_token_and_its_row_goes(string button, string expected)
    {
        var stub = new QuestionStub();
        stub.Set(QuestionStub.Question("p1"), QuestionStub.Question("p2", body: "Edit: other"));
        var (page, project) = await OpenAsync(stub);

        await Row(page, "p1").GetByTestId(button).ClickAsync();

        await Expect(Row(page, "p1")).ToHaveCountAsync(0, new() { Timeout = 2000 });
        await Expect(Row(page, "p2")).ToBeVisibleAsync();
        await Expect(page.GetByTestId("nav-questions-count")).ToHaveTextAsync("1");
        var answer = Assert.Single(stub.Answers);
        Assert.Equal("p1", answer.QuestionId);
        Assert.Equal($"Bearer {AnswerToken}", answer.Authorization); // the answer token, not the board token
        Assert.DoesNotContain(project.BoardToken, answer.Authorization, StringComparison.Ordinal);
        Assert.StartsWith("application/json", answer.ContentType, StringComparison.Ordinal);
        Assert.Equal(board.ServerUrl, answer.Origin);
        Assert.Equal(expected, System.Text.Json.JsonDocument.Parse(answer.Body!).RootElement.GetProperty("body").GetString());
    }

    [Fact]
    public async Task A_question_is_answered_with_text_enter_sends_an_empty_text_is_refused_and_controls_lock_while_sending()
    {
        var stub = new QuestionStub();
        stub.Set(QuestionStub.Question("t1", permission: false, body: "Which port?"));
        var release = new TaskCompletionSource();
        stub.OnAnswer = async (_, _) =>
        {
            await release.Task;
            return true;
        };
        var (page, _) = await OpenAsync(stub);
        var row = Row(page, "t1");

        await row.GetByTestId("q-input").PressAsync("Enter"); // empty
        await Expect(row.GetByTestId("q-error")).ToContainTextAsync("Write an answer");
        await row.GetByTestId("q-send").ClickAsync();
        Assert.Empty(stub.Answers);

        await row.GetByTestId("q-input").FillAsync("port 8080");
        await row.GetByTestId("q-input").PressAsync("Enter");

        await Expect(row.GetByTestId("q-send")).ToBeDisabledAsync();
        await Expect(row.GetByTestId("q-input")).ToBeDisabledAsync();
        await Expect(row.GetByTestId("q-error")).ToBeHiddenAsync();
        release.SetResult();
        await Expect(row).ToHaveCountAsync(0, new() { Timeout = 2000 });
        var answer = Assert.Single(stub.Answers);
        Assert.Contains("\"port 8080\"", answer.Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(409, "already_answered", "Already answered")]
    [InlineData(409, "question_expired", "expired")]
    public async Task A_refused_answer_shows_the_reason_in_the_row_and_the_controls_come_back(int status, string code, string text)
    {
        var stub = new QuestionStub();
        stub.Set(QuestionStub.Question("e1"));
        stub.OnAnswer = async (route, _) =>
        {
            await QuestionStub.FailAsync(route, status, code, "server text");
            return false;
        };
        var (page, _) = await OpenAsync(stub);

        await Row(page, "e1").GetByTestId("q-yes").ClickAsync();

        await Expect(Row(page, "e1").GetByTestId("q-error")).ToContainTextAsync(text);
        await Expect(Row(page, "e1").GetByTestId("q-yes")).ToBeEnabledAsync();
        await Expect(page.GetByTestId("questions-readonly")).ToBeHiddenAsync(); // the link itself is still fine
    }

    [Fact]
    public async Task A_revoked_or_expired_answer_link_says_how_to_get_a_new_one_and_the_page_turns_read_only()
    {
        var stub = new QuestionStub();
        stub.Set(QuestionStub.Question("u1"), QuestionStub.Question("u2"));
        stub.OnAnswer = async (route, _) =>
        {
            await QuestionStub.FailAsync(route, 401, "unauthorized", "token expired");
            return false;
        };
        var (page, _) = await OpenAsync(stub);

        await Row(page, "u1").GetByTestId("q-yes").ClickAsync();

        await Expect(page.GetByTestId("questions-readonly")).ToContainTextAsync("answer link expired or revoked");
        await Expect(page.GetByTestId("questions-readonly")).ToContainTextAsync("team board --web --answer");
        await Expect(Row(page, "u1").GetByTestId("q-command")).ToBeVisibleAsync();
        await Expect(Row(page, "u2").GetByTestId("q-yes")).ToHaveCountAsync(0);
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live"); // the board link itself still works
    }

    [Fact]
    public async Task Hostile_question_text_is_shown_as_text_only()
    {
        var stub = new QuestionStub();
        var hostile = "<img src=x onerror=\"window.pwned=1\"><script>window.pwned=2</script> \u001b[31m\u202e end";
        stub.Set(QuestionStub.Question("h1", from: "bad<b>", body: hostile, thread: "<i>t</i>", permission: false));
        var (page, _) = await OpenAsync(stub);

        await Expect(Row(page, "h1").GetByTestId("q-text")).ToContainTextAsync("<img src=x onerror=");
        await Expect(Row(page, "h1").GetByTestId("q-asker")).ToHaveTextAsync("bad<b>");
        await Expect(Row(page, "h1").GetByTestId("q-thread")).ToHaveTextAsync("<i>t</i>");
        await Expect(Row(page, "h1").Locator("img, script, b, i")).ToHaveCountAsync(0);
        Assert.Null(await page.EvaluateAsync<object?>("window.pwned"));
        var text = await Row(page, "h1").GetByTestId("q-text").TextContentAsync() ?? "";
        Assert.DoesNotContain('\u001b', text);
        Assert.DoesNotContain('\u202e', text);
        Assert.Contains("\\u001B", text, StringComparison.OrdinalIgnoreCase); // control characters are shown as escapes
    }

    [Fact]
    public async Task A_new_question_appears_live_and_a_closed_one_leaves_within_two_seconds()
    {
        var stub = new QuestionStub();
        var project = await board.SeedProjectAsync("q-live" + Guid.NewGuid().ToString("N")[..6]);
        var seed = new ProjectSeed(board, project);
        var agent = await seed.JoinAsync("asker");
        var page = await board.NewPageAsync();
        await stub.InstallAsync(page);
        await page.GotoAsync(project.AccessUrl + "&answer=" + AnswerToken);
        await page.GetByTestId("nav-questions").ClickAsync();
        await Expect(page.GetByTestId("questions-empty")).ToBeVisibleAsync();

        stub.Add(QuestionStub.Question("live1"));
        await seed.SendAsync(agent, ["human"], AgentTeam.Contracts.MessageType.Question, "may I?");
        await Expect(Row(page, "live1")).ToBeVisibleAsync(new() { Timeout = 2000 });

        stub.Remove("live1");
        await seed.SendAsync(agent, ["human"], AgentTeam.Contracts.MessageType.Info, "never mind"); // stands in for question.closed until T-33
        await Expect(Row(page, "live1")).ToHaveCountAsync(0, new() { Timeout = 2000 });
        await Expect(page.GetByTestId("questions-empty")).ToBeVisibleAsync();
    }

    [Fact(Skip = "Waiting for T-33 (be-dev): the server's question.closed event across two real pages (T013/T016).")]
    public Task An_answer_in_one_page_closes_the_question_in_another_within_two_seconds() => Task.CompletedTask;
}
