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

    [Theory]
    [InlineData(false, 200)]
    [InlineData(false, 401)]
    [InlineData(false, 409)]
    [InlineData(true, 200)]
    [InlineData(true, 409)]
    public async Task Expiring_board_access_does_not_hide_the_answer_result(bool inFlight, int status)
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stub = new QuestionStub();
        stub.Set(QuestionStub.Question("q1"));
        stub.OnAnswer = async (route, _) =>
        {
            await release.Task;
            if (status == 200) return true;
            await QuestionStub.FailAsync(route, status, status == 401 ? "unauthorized" : "question_expired", "expired");
            return false;
        };
        var (page, _) = await OpenAsync(stub);
        var row = Row(page, "q1");
        var yes = row.GetByTestId("q-yes");
        await Expect(yes).ToBeVisibleAsync();
        try
        {
            if (inFlight) await page.RunAndWaitForRequestAsync(() => yes.ClickAsync(), "**/questions/q1/answer");
            await page.RouteAsync("**/board/view", route => QuestionStub.FailAsync(route, 401, "unauthorized", "expired"));
            await Expect(page.GetByTestId("conn")).ToHaveTextAsync("unauthorized", new() { Timeout = 9000 });
        }
        finally
        {
            release.TrySetResult();
        }
        if (!inFlight) await yes.ClickAsync();
        if (status == 200) await Expect(row).ToHaveCountAsync(0);
        else await Expect(row.GetByTestId("q-error")).ToContainTextAsync(status == 401 ? "Answer link expired" : "question has expired");
        Assert.Single(stub.Answers);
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
        // pr-reviewer 007 (1): never "yes|no" in one command (a POSIX shell would run `yes` as a pipeline = grant by accident):
        // a permission has two separate commands, each copied on its own.
        await Expect(Row(page, "q1").GetByTestId("q-command-yes")).ToHaveTextAsync("team answer q1 yes");
        await Expect(Row(page, "q1").GetByTestId("q-command-no")).ToHaveTextAsync("team answer q1 no");
        await Expect(Row(page, "q1").GetByTestId("q-command")).ToHaveCountAsync(0);
        await Expect(Row(page, "q1").GetByTestId("q-copy")).ToHaveCountAsync(0);
        Assert.DoesNotContain("|", await Row(page, "q1").InnerTextAsync(), StringComparison.Ordinal);
        await Expect(Row(page, "q2").GetByTestId("q-command")).ToHaveTextAsync("team answer q2 \"<your answer>\"");
        await Expect(Row(page, "q1").GetByTestId("q-yes")).ToHaveCountAsync(0);
        await Expect(Row(page, "q2").GetByTestId("q-input")).ToHaveCountAsync(0);
        await Row(page, "q1").GetByTestId("q-copy-no").ClickAsync();
        await Expect(Row(page, "q1").GetByTestId("q-copy-no")).ToHaveTextAsync("Copied");
        await Expect(Row(page, "q1").GetByTestId("q-copy-yes")).ToHaveTextAsync("Copy yes"); // only the one that was clicked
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
        await Expect(Row(page, "u1").GetByTestId("q-command-yes")).ToBeVisibleAsync();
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

    /// <summary>pr-reviewer 007 (3): FR-002, no waiting for the 5 s poll or the 10 s sweep: the page ends an expired permission itself.</summary>
    [Fact]
    public async Task A_permission_whose_time_is_up_leaves_the_list_and_the_count_within_two_seconds_without_any_server_news()
    {
        var stub = new QuestionStub();
        var expires = DateTimeOffset.UtcNow.AddSeconds(12); // headroom for a slow page start under load
        stub.Set(
            QuestionStub.Question("short", expiresAt: expires), // the stub keeps returning it
            QuestionStub.Question("long", expiresAt: DateTimeOffset.UtcNow.AddMinutes(10)));
        var (page, _) = await OpenAsync(stub);
        await Expect(Row(page, "short")).ToBeVisibleAsync();
        await Expect(page.GetByTestId("nav-questions-count")).ToHaveTextAsync("2");

        // From here on the server's answers are held: only the page's own timer can end the row, and it must do so by
        // expiresAt + 2 s (a 5 s poll must not be able to hide a broken timer).
        var release = new TaskCompletionSource();
        stub.Gate = release.Task;
        var untilDeadline = Math.Max(1000, (int)(expires.AddSeconds(2) - DateTimeOffset.UtcNow).TotalMilliseconds);
        await Expect(Row(page, "short")).ToHaveCountAsync(0, new() { Timeout = untilDeadline });
        await Expect(page.GetByTestId("nav-questions-count")).ToHaveTextAsync("1", new() { Timeout = 1000 });
        await Expect(Row(page, "long")).ToBeVisibleAsync();

        await ReleaseStaleAnswersAsync(stub, release); // the server's list still holds the expired one: neither rows nor count may change
        await Expect(Row(page, "short")).ToHaveCountAsync(0);
        await Expect(page.GetByTestId("nav-questions-count")).ToHaveTextAsync("1");
        await Expect(page.GetByTestId("questions").Locator("[data-testid^='question-']")).ToHaveCountAsync(1);
    }

    /// <summary>pr-reviewer 007 round 2 (3): a stale list is filtered before it is stored and counted, so count and empty text agree with the rows.</summary>
    [Fact]
    public async Task A_stale_list_with_only_an_expired_permission_keeps_the_count_hidden_and_the_empty_text_shown()
    {
        var stub = new QuestionStub();
        var expires = DateTimeOffset.UtcNow.AddSeconds(12);
        stub.Set(QuestionStub.Question("only", expiresAt: expires));
        var (page, _) = await OpenAsync(stub);
        await Expect(Row(page, "only")).ToBeVisibleAsync();

        var release = new TaskCompletionSource();
        stub.Gate = release.Task;
        var untilDeadline = Math.Max(1000, (int)(expires.AddSeconds(2) - DateTimeOffset.UtcNow).TotalMilliseconds);
        await Expect(Row(page, "only")).ToHaveCountAsync(0, new() { Timeout = untilDeadline });
        await Expect(page.GetByTestId("nav-questions-count")).ToBeHiddenAsync(new() { Timeout = 1000 });
        await Expect(page.GetByTestId("questions-empty")).ToBeVisibleAsync();

        await ReleaseStaleAnswersAsync(stub, release);

        await Expect(page.GetByTestId("nav-questions-count")).ToBeHiddenAsync();
        await Expect(page.GetByTestId("questions-empty")).ToBeVisibleAsync();
        await Expect(Row(page, "only")).ToHaveCountAsync(0);
    }

    /// <summary>
    /// Waits until the page has asked for the open questions again while the answers were held (it polls every 5 s), then lets
    /// the held (stale) answers through and gives the page time to show them.
    /// </summary>
    private static async Task ReleaseStaleAnswersAsync(QuestionStub stub, TaskCompletionSource release)
    {
        var seen = stub.CallsAtGate; // a request the page made after the answers were held is waiting now
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (stub.OpenCalls <= seen)
        {
            Assert.True(DateTime.UtcNow < deadline, "the page did not refresh the open questions");
            await Task.Delay(50);
        }
        release.SetResult();
        stub.Gate = null;
        await Task.Delay(500);
    }

    /// <summary>pr-reviewer 007 (2): a fresh link is the capability it carries, not the old one of the tab.</summary>
    [Fact]
    public async Task A_fresh_read_only_link_in_the_same_tab_does_not_inherit_the_old_answer_token()
    {
        var stub = new QuestionStub();
        stub.Set(QuestionStub.Question("q1"));
        var (page, project) = await OpenAsync(stub);
        await Expect(Row(page, "q1").GetByTestId("q-yes")).ToBeVisibleAsync();

        await page.GotoAsync(project.AccessUrl); // the same project, a link without an answer token
        await page.GetByTestId("nav-questions").ClickAsync();

        await Expect(page.GetByTestId("questions-readonly")).ToBeVisibleAsync();
        await Expect(Row(page, "q1").GetByTestId("q-yes")).ToHaveCountAsync(0);
        Assert.Null(await page.EvaluateAsync<string?>($"sessionStorage.getItem('agent-team.answer-token.{project.Id}')"));
    }

    /// <summary>pr-reviewer 007 round 2 (2): on the SAME path only the hash changes (no page load): the new link must still replace the capabilities.</summary>
    [Fact]
    public async Task A_fresh_read_only_link_opened_on_the_questions_path_replaces_the_active_answer_token()
    {
        var stub = new QuestionStub();
        stub.Set(QuestionStub.Question("q1"));
        var (page, project) = await OpenAsync(stub); // ends on /board/{pid}/questions with the answer token active
        await Expect(Row(page, "q1").GetByTestId("q-yes")).ToBeVisibleAsync();
        var readOnlyLink = board.PageUrl(project.Id) + "/questions" + project.AccessUrl[project.AccessUrl.IndexOf('#', StringComparison.Ordinal)..];

        await page.GotoAsync(readOnlyLink);

        await Expect(page.GetByTestId("questions-readonly")).ToBeVisibleAsync();
        await Expect(Row(page, "q1").GetByTestId("q-yes")).ToHaveCountAsync(0);
        Assert.DoesNotContain("#", page.Url, StringComparison.Ordinal); // the fragment is taken and removed
        Assert.Null(await page.EvaluateAsync<string?>($"sessionStorage.getItem('agent-team.answer-token.{project.Id}')"));
        Assert.Empty(stub.Answers);
    }

    // The answer in one page closing the question in another (the server's question.closed) is in RealServerTests.
}
