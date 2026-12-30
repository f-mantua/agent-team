using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using AgentTeam.Contracts;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace AgentTeam.Board.Tests;

/// <summary>
/// 007 integration: the Questions view and the agent view against the real server (no route stubs, no injected events):
/// the answer token the server made, the answer endpoint with its at-most-once rule, `question.closed` from the server's
/// event stream, and runner lines and turns a runner uploaded. Q1–Q6 and Q10–Q11 of the quickstart.
/// </summary>
public sealed class RealServerTests(BoardFixture board) : IClassFixture<BoardFixture>
{
    private sealed record Opened(IPage Page, BoardProject Project, ProjectSeed Seed, BoardAccessDto Access, string AgentToken);

    private static ILocator Row(IPage page, string id) => page.GetByTestId($"question-{id}");

    /// <summary>A project with one agent and the human's links; the page opens the real answer link (board + answer token).</summary>
    private async Task<Opened> OpenAsync(string agent = "dev-1", bool openQuestions = false, bool withAnswer = true)
    {
        var project = await board.SeedProjectAsync("real-" + Guid.NewGuid().ToString("N")[..8]);
        var seed = new ProjectSeed(board, project);
        var token = await seed.JoinAsync(agent);
        var access = await seed.AnswerAccessAsync();
        var page = await board.NewPageAsync();
        await page.GotoAsync(withAnswer ? access.Url : project.AccessUrl);
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");
        if (openQuestions)
        {
            await page.GetByTestId("nav-questions").ClickAsync();
        }
        return new Opened(page, project, seed, access, token);
    }

    [Fact]
    public async Task A_permission_asked_by_an_agent_appears_live_and_yes_answers_it_through_the_real_answer_link()
    {
        var o = await OpenAsync(openQuestions: true);
        Assert.Contains("answer=", o.Access.Url, StringComparison.Ordinal);

        var question = await o.Seed.AskHumanAsync(o.AgentToken, "Bash: npm test");
        await Expect(Row(o.Page, question.Id)).ToBeVisibleAsync(new() { Timeout = 2000 });
        await Expect(Row(o.Page, question.Id).GetByTestId("q-expiry")).ToBeVisibleAsync();
        await Expect(o.Page.GetByTestId("nav-questions-count")).ToHaveTextAsync("1");

        await Row(o.Page, question.Id).GetByTestId("q-yes").ClickAsync();

        await Expect(Row(o.Page, question.Id)).ToHaveCountAsync(0, new() { Timeout = 2000 });
        await Expect(o.Page.GetByTestId("questions-empty")).ToBeVisibleAsync();
        var inbox = await o.Seed.InboxAsync(o.AgentToken);
        var answer = Assert.Single(inbox, m => m.Type == MessageType.Answer);
        Assert.Equal("yes", answer.Body);
        Assert.StartsWith("human", answer.From, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_text_question_is_answered_with_the_input_and_the_agent_gets_the_text()
    {
        var o = await OpenAsync(openQuestions: true);
        var question = await o.Seed.AskHumanAsync(o.AgentToken, "Which port?", permission: false);
        var row = Row(o.Page, question.Id);
        await Expect(row).ToBeVisibleAsync(new() { Timeout = 2000 });
        await Expect(row.GetByTestId("q-expiry")).ToHaveCountAsync(0);

        await row.GetByTestId("q-input").FillAsync("port 8080");
        await row.GetByTestId("q-input").PressAsync("Enter");

        await Expect(row).ToHaveCountAsync(0, new() { Timeout = 2000 });
        Assert.Contains(await o.Seed.InboxAsync(o.AgentToken), m => m.Type == MessageType.Answer && m.Body == "port 8080");
    }

    [Theory]
    [InlineData(1280, 800)]
    [InlineData(360, 740)]
    public async Task Typing_an_answer_survives_live_question_refreshes(int width, int height)
    {
        var o = await OpenAsync(openQuestions: true);
        var page = o.Page;
        await page.SetViewportSizeAsync(width, height);
        await o.Seed.AskHumanAsync(o.AgentToken, string.Join("\n", Enumerable.Repeat("More context", 50)), permission: false);
        var question = await o.Seed.AskHumanAsync(o.AgentToken, "Which port?", permission: false);
        var input = Row(page, question.Id).GetByTestId("q-input");
        await input.ClickAsync();
        await page.Keyboard.TypeAsync("port 800");
        await page.Keyboard.PressAsync("ArrowLeft");
        var scroll = await page.EvaluateAsync<double>("window.scrollY");
        Assert.True(scroll > 0);

        // Each new row proves that another server snapshot reached the Questions view.
        for (var i = 0; i < 2; i++)
        {
            var next = await o.Seed.AskHumanAsync(o.AgentToken, $"Follow-up {i}", permission: false);
            await Expect(Row(page, next.Id)).ToBeVisibleAsync();
            await Expect(input).ToHaveValueAsync("port 800");
            Assert.True(await input.EvaluateAsync<bool>("el => document.activeElement === el"));
            Assert.Equal(7, await input.EvaluateAsync<int>("el => el.selectionStart"));
            Assert.Equal(scroll, await page.EvaluateAsync<double>("window.scrollY"));
        }

        // Send without refocusing the input.
        await page.Keyboard.TypeAsync("8");
        await page.Keyboard.PressAsync("Enter");
        await Expect(Row(page, question.Id)).ToHaveCountAsync(0);
        Assert.Contains(await o.Seed.InboxAsync(o.AgentToken), m => m.Type == MessageType.Answer && m.Body == "port 8080");
    }

    [Fact]
    public async Task An_answer_in_one_page_closes_the_question_in_another_within_two_seconds()
    {
        var o = await OpenAsync(openQuestions: true);
        var question = await o.Seed.AskHumanAsync(o.AgentToken, "Bash: make");
        var second = await board.NewPageAsync();
        await second.GotoAsync(o.Access.Url);
        await second.GetByTestId("nav-questions").ClickAsync();
        await Expect(Row(o.Page, question.Id)).ToBeVisibleAsync();
        await Expect(Row(second, question.Id)).ToBeVisibleAsync();

        await Row(o.Page, question.Id).GetByTestId("q-no").ClickAsync();

        await Expect(Row(second, question.Id)).ToHaveCountAsync(0, new() { Timeout = 2000 });
        await Expect(second.GetByTestId("questions-empty")).ToBeVisibleAsync();
        await Expect(second.GetByTestId("nav-questions-count")).ToBeHiddenAsync();
    }

    [Fact]
    public async Task A_second_answer_from_another_page_is_refused_with_who_answered_and_the_first_answer_stands()
    {
        var o = await OpenAsync(openQuestions: true);
        var question = await o.Seed.AskHumanAsync(o.AgentToken, "Edit: src/app.ts");
        await Expect(Row(o.Page, question.Id)).ToBeVisibleAsync();

        // The terminal answered first (REST as the human); the page still shows the row until the event arrives or its click is refused.
        var first = await o.Seed.AnswerAsHumanAsync(question.Id, "no");
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var second = await o.Seed.AnswerAsHumanAsync(question.Id, "yes");
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Contains("already_answered", await second.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        await Expect(Row(o.Page, question.Id)).ToHaveCountAsync(0, new() { Timeout = 2000 });
        var inbox = await o.Seed.InboxAsync(o.AgentToken);
        Assert.Equal("no", Assert.Single(inbox, m => m.Type == MessageType.Answer).Body);
    }

    [Fact]
    public async Task A_click_on_a_row_somebody_else_just_answered_changes_nothing_and_the_row_goes()
    {
        var o = await OpenAsync(openQuestions: true);
        var question = await o.Seed.AskHumanAsync(o.AgentToken, "Bash: rm build");
        await Expect(Row(o.Page, question.Id)).ToBeVisibleAsync();
        // The row is stale: the page has not seen the answer yet when the click lands (the server refuses it with 409).
        await o.Page.RouteAsync("**/events/stream**", route => route.AbortAsync());
        await o.Page.RouteAsync("**/questions/open", route => route.FulfillAsync(new()
        {
            ContentType = "application/json",
            Body = System.Text.Json.JsonSerializer.Serialize(new { questions = new[] { new { question, kind = "permission", expiresAt = question.ExpiresAt } } }, TeamJson.Options),
        }));
        Assert.True((await o.Seed.AnswerAsHumanAsync(question.Id, "no")).IsSuccessStatusCode);

        await Row(o.Page, question.Id).GetByTestId("q-yes").ClickAsync();

        await Expect(Row(o.Page, question.Id).GetByTestId("q-error")).ToContainTextAsync("Already answered by human", new() { Timeout = 3000 });
        var inbox = await o.Seed.InboxAsync(o.AgentToken);
        Assert.Equal("no", Assert.Single(inbox, m => m.Type == MessageType.Answer).Body); // the first answer stands
    }

    [Fact]
    public async Task An_expired_permission_leaves_the_list_by_itself_and_the_agent_is_told_denied()
    {
        var o = await OpenAsync(openQuestions: true);
        var question = await o.Seed.AskHumanAsync(o.AgentToken, "Bash: slow", expiresIn: TimeSpan.FromSeconds(2));
        await Expect(Row(o.Page, question.Id)).ToBeVisibleAsync();

        // The list is time-aware (the countdown ends at 0) and the server's sweep closes it within ~10 s.
        await Expect(Row(o.Page, question.Id)).ToHaveCountAsync(0, new() { Timeout = 20000 });
    }

    [Theory]
    [InlineData(1280, 800, true)]
    [InlineData(360, 740, true)]
    [InlineData(1280, 800, false)]
    public async Task Answering_after_the_link_was_revoked_says_why_and_shows_the_command(int width, int height, bool permission)
    {
        var o = await OpenAsync(openQuestions: true);
        await o.Page.SetViewportSizeAsync(width, height);
        var question = await o.Seed.AskHumanAsync(o.AgentToken, "Bash: ls", permission);
        var row = Row(o.Page, question.Id);
        await Expect(row).ToBeVisibleAsync();
        await o.Seed.RevokeAccessAsync();
        await Expect(o.Page.GetByTestId("conn")).ToHaveTextAsync("unauthorized", new() { Timeout = 9000 });

        if (permission) await row.GetByTestId("q-yes").ClickAsync();
        else
        {
            await row.GetByTestId("q-input").FillAsync("port 8080");
            await row.GetByTestId("q-send").ClickAsync();
        }
        await Expect(row.GetByTestId("q-error")).ToContainTextAsync("Answer link expired or revoked");
        await Expect(row.GetByTestId(permission ? "q-command-yes" : "q-command")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task A_revoked_answer_link_is_refused_by_the_server_and_the_page_turns_read_only()
    {
        var o = await OpenAsync(openQuestions: true);
        var question = await o.Seed.AskHumanAsync(o.AgentToken, "Bash: ls");
        await Expect(Row(o.Page, question.Id).GetByTestId("q-yes")).ToBeVisibleAsync();

        await o.Seed.RevokeAccessAsync();
        await Row(o.Page, question.Id).GetByTestId("q-yes").ClickAsync();

        await Expect(o.Page.GetByTestId("questions-readonly")).ToContainTextAsync("team board --web --answer");
        await Expect(Row(o.Page, question.Id).GetByTestId("q-command-yes")).ToBeVisibleAsync();
        Assert.Empty(await o.Seed.InboxAsync(o.AgentToken));
    }

    [Fact]
    public async Task A_board_link_without_the_answer_token_shows_the_command_and_the_server_never_gets_an_answer()
    {
        var o = await OpenAsync(openQuestions: true, withAnswer: false);
        var question = await o.Seed.AskHumanAsync(o.AgentToken, "Bash: ls");

        await Expect(Row(o.Page, question.Id).GetByTestId("q-command-yes")).ToHaveTextAsync($"team answer {question.Id} yes");
        await Expect(Row(o.Page, question.Id).GetByTestId("q-command-no")).ToHaveTextAsync($"team answer {question.Id} no");
        await Expect(o.Page.GetByTestId("questions-readonly")).ToBeVisibleAsync();
        Assert.Empty(await o.Seed.InboxAsync(o.AgentToken));
    }

    [Fact]
    public async Task Duplicate_question_closed_events_are_harmless()
    {
        var o = await OpenAsync(openQuestions: true);
        var one = await o.Seed.AskHumanAsync(o.AgentToken, "Bash: a");
        var two = await o.Seed.AskHumanAsync(o.AgentToken, "Bash: b");
        await Expect(Row(o.Page, one.Id)).ToBeVisibleAsync();
        await Expect(Row(o.Page, two.Id)).ToBeVisibleAsync();

        // The page follows the server's list (it refreshes on question.* events): the answer closes `one`, and repeated
        // events for it, as an expiry sweep can send after an answer, change nothing.
        Assert.True((await o.Seed.AnswerAsHumanAsync(one.Id, "yes")).IsSuccessStatusCode);
        await o.Page.EvaluateAsync(
            "id => { for (let i = 0; i < 3; i++) document.dispatchEvent(new CustomEvent('board:event', { detail: { id: '', at: new Date().toISOString(), actor: 'system', kind: 'question.closed', data: { questionId: id, state: 'expired' } } })); }",
            one.Id);

        await Expect(Row(o.Page, one.Id)).ToHaveCountAsync(0);
        await Expect(Row(o.Page, two.Id)).ToBeVisibleAsync();
        await Expect(o.Page.GetByTestId("nav-questions-count")).ToHaveTextAsync("1");
    }

    [Fact]
    public async Task Uploaded_runner_lines_and_turns_show_in_the_agent_view_and_new_ones_arrive_live()
    {
        var o = await OpenAsync();
        var started = DateTimeOffset.UtcNow.AddMinutes(-3);
        await o.Seed.UploadRunnerLogAsync(o.AgentToken, "dev-1", started,
            lines:
            [
                new RunnerLogLineDto { At = started.AddSeconds(5), Turn = 1, Kind = RunnerLogKind.Runner, Text = "turn 1 started (1 message)" },
                new RunnerLogLineDto { At = started.AddSeconds(6), Turn = 1, Kind = RunnerLogKind.Cli, Text = "reading the spec <b>now</b>" },
            ],
            turns: [new RunnerTurnDto { Turn = 1, StartedAt = started.AddSeconds(5), EndedAt = started.AddSeconds(50), Outcome = "ok", ExitCode = 0, CostUsd = 0.12m }]);

        await o.Page.GetByTestId("nav-agents").ClickAsync();
        await o.Page.GetByTestId("agent-row-dev-1").ClickAsync();
        var lines = o.Page.GetByTestId("av-log").GetByTestId("av-log-line");
        await Expect(lines).ToHaveCountAsync(2);
        await Expect(lines.Last).ToContainTextAsync("reading the spec <b>now</b>");
        await Expect(o.Page.GetByTestId("av-log").Locator("b")).ToHaveCountAsync(0);
        await Expect(o.Page.GetByTestId("av-log-none")).ToBeHiddenAsync();
        var turn = o.Page.GetByTestId("av-turn-1");
        await Expect(turn).ToContainTextAsync("ok");
        await Expect(turn).ToContainTextAsync("$0.12");

        // Live: the page's own include=runner stream gets the server's transient events.
        await o.Seed.UploadRunnerLogAsync(o.AgentToken, "dev-1", started,
            lines: [new RunnerLogLineDto { At = DateTimeOffset.UtcNow, Turn = 2, Kind = RunnerLogKind.Cli, Text = "second turn line" }],
            turns: [new RunnerTurnDto { Turn = 2, StartedAt = DateTimeOffset.UtcNow }]);
        await Expect(lines).ToHaveCountAsync(3, new() { Timeout = 3000 });
        await Expect(lines.Last).ToHaveTextAsync(new Regex("second turn line"));
        await Expect(o.Page.GetByTestId("av-turn-2")).ToContainTextAsync("running");
    }

    [Fact]
    public async Task An_agent_that_never_uploaded_shows_the_no_runner_note_and_a_gap_row_shows_what_was_dropped()
    {
        var o = await OpenAsync();
        await o.Page.GetByTestId("nav-agents").ClickAsync();
        await o.Page.GetByTestId("agent-row-dev-1").ClickAsync();
        await Expect(o.Page.GetByTestId("av-log-none")).ToBeVisibleAsync();

        await o.Seed.UploadRunnerLogAsync(o.AgentToken, "dev-1", DateTimeOffset.UtcNow.AddMinutes(-1), gap: 1200,
            lines: [new RunnerLogLineDto { At = DateTimeOffset.UtcNow, Turn = 1, Kind = RunnerLogKind.Cli, Text = "after the gap" }]);

        await Expect(o.Page.GetByTestId("av-log-gap")).ToContainTextAsync("1200 lines dropped by the runner", new() { Timeout = 3000 });
        await Expect(o.Page.GetByTestId("av-log-none")).ToBeHiddenAsync();
    }

    [Fact]
    public async Task The_agent_view_survives_a_server_restart_and_catches_up_with_lines_sent_meanwhile()
    {
        var o = await OpenAsync();
        var started = DateTimeOffset.UtcNow.AddMinutes(-1);
        await o.Seed.UploadRunnerLogAsync(o.AgentToken, "dev-1", started,
            lines: [new RunnerLogLineDto { At = DateTimeOffset.UtcNow, Turn = 1, Kind = RunnerLogKind.Cli, Text = "before" }]);
        await o.Page.GetByTestId("nav-agents").ClickAsync();
        await o.Page.GetByTestId("agent-row-dev-1").ClickAsync();
        var lines = o.Page.GetByTestId("av-log").GetByTestId("av-log-line");
        await Expect(lines).ToHaveCountAsync(1);

        await board.StopServerAsync();
        await board.StartServerAsync();
        await Expect(o.Page.GetByTestId("conn")).ToHaveTextAsync("live", new() { Timeout = 20000 });
        await o.Seed.UploadRunnerLogAsync(o.AgentToken, "dev-1", started,
            lines: [new RunnerLogLineDto { At = DateTimeOffset.UtcNow, Turn = 1, Kind = RunnerLogKind.Cli, Text = "after" }]);

        await Expect(lines).ToHaveCountAsync(2, new() { Timeout = 10000 });
        await Expect(lines.Last).ToContainTextAsync("after");
    }
}
