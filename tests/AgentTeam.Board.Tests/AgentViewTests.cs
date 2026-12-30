using System.Text.RegularExpressions;
using AgentTeam.Contracts;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace AgentTeam.Board.Tests;

/// <summary>
/// 007 US3 UI (T025): the Agents list and the agent view (contracts/board-ui.md). The runner-log endpoints and the open
/// questions are be-dev's T-33; here they are stubs (<see cref="RunnerLogStub"/>, <see cref="QuestionStub"/>) and live
/// log events are injected on the page's event bus, so these tests pin what the page asks for and shows. The real round
/// trip (a runner turn visible in the browser) is quickstart Q10.
/// </summary>
public sealed class AgentViewTests(BoardFixture board) : IClassFixture<BoardFixture>
{
    private const string AnswerToken = "ans-token_123";

    private sealed record Opened(IPage Page, BoardProject Project, ProjectSeed Seed, string AgentToken, RunnerLogStub Log, QuestionStub Questions);

    private async Task<Opened> OpenAsync(string agent = "fe-dev", bool answerToken = true, Action<RunnerLogStub>? configure = null,
        Action<QuestionStub>? openQuestions = null)
    {
        var project = await board.SeedProjectAsync("av-" + Guid.NewGuid().ToString("N")[..8]);
        var seed = new ProjectSeed(board, project);
        var token = await seed.JoinAsync(agent, Roles.Dev, cliKind: CliKind.Claude);
        var log = new RunnerLogStub();
        configure?.Invoke(log);
        var questions = new QuestionStub();
        openQuestions?.Invoke(questions); // before the page loads, so the first fetch has them
        var page = await board.NewPageAsync();
        await log.InstallAsync(page);
        await questions.InstallAsync(page);
        await page.GotoAsync(project.AccessUrl + (answerToken ? "&answer=" + AnswerToken : ""));
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");
        return new Opened(page, project, seed, token, log, questions);
    }

    private static async Task GoToAgentAsync(IPage page, string agent)
    {
        await page.GetByTestId("nav-agents").ClickAsync();
        await page.GetByTestId($"agent-row-{agent}").ClickAsync();
        await Expect(page.GetByTestId("agent-view")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task Message_agent_starts_a_normal_draft_for_only_that_agent()
    {
        var project = await board.SeedProjectAsync("compose", write: true);
        var seed = new ProjectSeed(board, project);
        await seed.CreateTeamAsync("frontend");
        var alice = await seed.JoinAsync("alice", team: "frontend");
        var bob = await seed.JoinAsync("bob");
        var page = await board.OpenBoardAsync(project);
        await page.SetViewportSizeAsync(360, 800);
        await page.GetByTestId("message-kind").SelectOptionAsync("directive");
        await page.GetByTestId("directive-to").Locator("summary").ClickAsync();
        await page.GetByTestId("to-@all").CheckAsync();
        await GoToAgentAsync(page, "alice");
        await Expect(page.GetByTestId("av-compose")).ToBeVisibleAsync();
        await page.GetByTestId("av-compose").PressAsync("Enter");
        await Expect(page.GetByTestId("directive-body")).ToBeFocusedAsync();
        await Expect(page.GetByTestId("message-kind")).ToHaveValueAsync("info");
        await Expect(page.GetByTestId("directive-to").Locator("summary")).ToHaveTextAsync("Recipients: alice@frontend");
        await page.Keyboard.TypeAsync("Please check the layout");
        await page.GetByTestId("preview").ClickAsync();
        await page.GetByTestId("send").ClickAsync();
        await Expect(page.Locator("#writer output")).ToHaveTextAsync("Sent");
        Assert.Equal(MessageType.Info, Assert.Single(await seed.InboxAsync(alice)).Type);
        Assert.Empty(await seed.InboxAsync(bob));
    }

    [Fact]
    public async Task The_agents_list_shows_role_cli_status_task_unread_and_open_questions_per_agent()
    {
        var o = await OpenAsync(openQuestions: q =>
            q.Set(QuestionStub.Question("q1", "fe-dev"), QuestionStub.Question("q2", "fe-dev", permission: false, body: "which port?")));
        await o.Seed.JoinAsync("be-dev", Roles.Dev, cliKind: CliKind.Codex);
        var task = await o.Seed.CreateTaskAsync("Build the login page", assignee: "fe-dev");
        await o.Seed.ClaimAsync(o.AgentToken, task.Id);
        await o.Seed.SendAsync(o.Seed.Human, ["fe-dev"], MessageType.Info, "hello");

        await o.Page.GetByTestId("nav-agents").ClickAsync();

        var row = o.Page.GetByTestId("agent-row-fe-dev");
        await Expect(row.GetByTestId("agent-row-name")).ToHaveTextAsync("fe-dev");
        await Expect(row).ToContainTextAsync("dev");
        await Expect(row).ToContainTextAsync("claude");
        await Expect(row.GetByTestId("agent-row-status")).ToBeVisibleAsync();
        await Expect(row.GetByTestId("agent-row-task")).ToContainTextAsync(task.Number.ToString());
        await Expect(row.GetByTestId("agent-row-unread")).ToHaveTextAsync(new Regex(@"^[1-9]\d* unread$"), new() { Timeout = 7000 });
        await Expect(row.GetByTestId("agent-row-questions")).ToHaveTextAsync("2 questions");
        await Expect(o.Page.GetByTestId("agent-row-be-dev").GetByTestId("agent-row-questions")).ToHaveTextAsync("0 questions");
        await Expect(o.Page.GetByTestId("agent-row-be-dev")).ToContainTextAsync("codex");
    }

    [Fact]
    public async Task The_header_shows_name_role_cli_status_current_task_and_reserved_files()
    {
        var o = await OpenAsync();
        var task = await o.Seed.CreateTaskAsync("Build the login page", assignee: "fe-dev");
        await o.Seed.ClaimAsync(o.AgentToken, task.Id);
        await o.Seed.ReserveAsync(o.AgentToken, "src/login/**", "docs/login.md");

        await GoToAgentAsync(o.Page, "fe-dev");

        var view = o.Page.GetByTestId("agent-view");
        await Expect(view.GetByTestId("av-compose")).ToBeHiddenAsync();
        await Expect(view.GetByTestId("av-name")).ToHaveTextAsync("fe-dev");
        await Expect(view).ToContainTextAsync("dev");
        await Expect(view).ToContainTextAsync("claude");
        await Expect(view.GetByTestId("av-status")).ToBeVisibleAsync();
        await Expect(view.GetByTestId("av-task")).ToContainTextAsync(task.Number.ToString());
        await Expect(view.GetByTestId("av-files")).ToContainTextAsync("src/login/**");
        await Expect(view.GetByTestId("av-files")).ToContainTextAsync("docs/login.md");
    }

    [Fact]
    public async Task Its_open_questions_are_answerable_there_and_other_agents_questions_are_not_shown()
    {
        var o = await OpenAsync(openQuestions: q => q.Set(QuestionStub.Question("mine", "fe-dev"), QuestionStub.Question("other", "be-dev", body: "Edit: x")));
        await o.Seed.JoinAsync("be-dev");

        await GoToAgentAsync(o.Page, "fe-dev");

        var section = o.Page.GetByTestId("av-questions");
        await Expect(section.GetByTestId("question-mine")).ToBeVisibleAsync();
        await Expect(section.GetByTestId("question-other")).ToHaveCountAsync(0);
        await section.GetByTestId("question-mine").GetByTestId("q-yes").ClickAsync();
        await Expect(section.GetByTestId("question-mine")).ToHaveCountAsync(0, new() { Timeout = 2000 });
        Assert.Equal("Bearer " + AnswerToken, Assert.Single(o.Questions.Answers).Authorization);
        await Expect(o.Page.GetByTestId("av-questions-empty")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task Without_an_answer_token_the_agents_questions_show_the_terminal_command()
    {
        var o = await OpenAsync(answerToken: false, openQuestions: q => q.Set(QuestionStub.Question("mine", "fe-dev")));

        await GoToAgentAsync(o.Page, "fe-dev");

        await Expect(o.Page.GetByTestId("av-questions").GetByTestId("q-command-yes")).ToHaveTextAsync("team answer mine yes");
        await Expect(o.Page.GetByTestId("av-questions").GetByTestId("q-yes")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task The_last_turns_show_start_duration_outcome_and_cost_and_a_new_turn_arrives_live()
    {
        var started = DateTimeOffset.UtcNow.AddMinutes(-10);
        var o = await OpenAsync(configure: log =>
        {
            log.Turns.Add(QuestionlessTurn(2, started.AddMinutes(5), started.AddMinutes(7), "ok", 0.12m));
            log.Turns.Add(QuestionlessTurn(1, started, started.AddSeconds(45), "failed", null));
        });

        await GoToAgentAsync(o.Page, "fe-dev");

        var turns = o.Page.GetByTestId("av-turns");
        await Expect(turns.GetByTestId("av-turn-2")).ToContainTextAsync("2m 0s");
        await Expect(turns.GetByTestId("av-turn-2")).ToContainTextAsync("ok");
        await Expect(turns.GetByTestId("av-turn-2")).ToContainTextAsync("$0.12");
        await Expect(turns.GetByTestId("av-turn-1")).ToContainTextAsync("45s");
        await Expect(turns.GetByTestId("av-turn-1")).ToContainTextAsync("failed");
        await Expect(turns.GetByTestId("av-turn-rows").Locator("li").First).ToHaveAttributeAsync("data-testid", "av-turn-2"); // newest first

        await RunnerLogStub.PublishTurnAsync(o.Page, "fe-dev", RunnerLogStub.Turn(3, DateTimeOffset.UtcNow, null, null));
        await Expect(turns.GetByTestId("av-turn-3")).ToContainTextAsync("running");
        await Expect(turns.GetByTestId("av-turn-rows").Locator("li").First).ToHaveAttributeAsync("data-testid", "av-turn-3");
        await RunnerLogStub.PublishTurnAsync(o.Page, "other-agent", RunnerLogStub.Turn(9, DateTimeOffset.UtcNow, null, null));
        await Expect(turns.GetByTestId("av-turn-9")).ToHaveCountAsync(0);
    }

    private static object QuestionlessTurn(int turn, DateTimeOffset startedAt, DateTimeOffset endedAt, string outcome, decimal? cost) =>
        RunnerLogStub.Turn(turn, startedAt, endedAt, outcome, cost);

    [Fact]
    public async Task The_log_starts_with_what_the_server_has_and_follows_new_lines_scrolling_with_them()
    {
        var o = await OpenAsync();
        o.Log.AddLines(Enumerable.Range(1, 80).Select(i => $"line {i}").ToArray());
        await GoToAgentAsync(o.Page, "fe-dev");
        var lines = o.Page.GetByTestId("av-log").GetByTestId("av-log-line");
        await Expect(lines).ToHaveCountAsync(80);
        await Expect(o.Page.GetByTestId("av-log-none")).ToBeHiddenAsync();
        Assert.True(await AtBottomAsync(o.Page), "the log starts at the newest line");

        await RunnerLogStub.PublishLinesAsync(o.Page, "fe-dev", RunnerLogStub.Line(81, "tool: Bash npm test"), RunnerLogStub.Line(82, "claude: done"));

        await Expect(lines).ToHaveCountAsync(82);
        await Expect(lines.Last).ToContainTextAsync("claude: done");
        Assert.True(await AtBottomAsync(o.Page), "new lines scroll into view while the user is at the end");
        await RunnerLogStub.PublishLinesAsync(o.Page, "fe-dev", RunnerLogStub.Line(82, "again 82")); // already seen: no duplicate
        await RunnerLogStub.PublishLinesAsync(o.Page, "someone-else", RunnerLogStub.Line(83, "not mine"));
        await Expect(lines).ToHaveCountAsync(82);
    }

    [Fact]
    public async Task Scrolling_up_holds_the_view_until_jump_to_latest()
    {
        var o = await OpenAsync();
        o.Log.AddLines(Enumerable.Range(1, 80).Select(i => $"line {i}").ToArray());
        await GoToAgentAsync(o.Page, "fe-dev");
        var lines = o.Page.GetByTestId("av-log").GetByTestId("av-log-line");
        await Expect(lines).ToHaveCountAsync(80);
        await o.Page.GetByTestId("av-log-lines").EvaluateAsync("e => { e.scrollTop = 0; }");
        await Expect(o.Page.GetByTestId("av-log-latest")).ToBeHiddenAsync();

        await RunnerLogStub.PublishLinesAsync(o.Page, "fe-dev", RunnerLogStub.Line(81, "new while reading"));

        await Expect(lines).ToHaveCountAsync(81);
        Assert.Equal(0, await o.Page.GetByTestId("av-log-lines").EvaluateAsync<int>("e => Math.round(e.scrollTop)"));
        await Expect(o.Page.GetByTestId("av-log-latest")).ToBeVisibleAsync();
        await o.Page.GetByTestId("av-log-latest").ClickAsync();
        Assert.True(await AtBottomAsync(o.Page));
        await Expect(o.Page.GetByTestId("av-log-latest")).ToBeHiddenAsync();
    }

    private static async Task<bool> AtBottomAsync(IPage page) =>
        await page.GetByTestId("av-log-lines").EvaluateAsync<bool>("e => e.scrollHeight - e.scrollTop - e.clientHeight <= 8");

    [Fact]
    public async Task A_gap_shows_as_its_own_row_and_a_stream_that_comes_back_asks_for_the_missed_lines()
    {
        var o = await OpenAsync();
        o.Log.AddLines("first", "second");
        await GoToAgentAsync(o.Page, "fe-dev");
        await Expect(o.Page.GetByTestId("av-log-line")).ToHaveCountAsync(2);

        await RunnerLogStub.PublishLinesAsync(o.Page, "fe-dev", RunnerLogStub.Line(3, "1200 lines were not sent", kind: "gap", turn: null), RunnerLogStub.Line(4, "after the gap"));

        await Expect(o.Page.GetByTestId("av-log-gap")).ToContainTextAsync("1200 lines were not sent");
        await Expect(o.Page.GetByTestId("av-log-line")).ToHaveCountAsync(3);
        Assert.Contains(o.Log.LogRequests, url => url.Contains("limit=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_agent_without_a_runner_log_says_so_and_a_later_line_replaces_the_text()
    {
        var o = await OpenAsync(configure: log => log.HasRunner = false);

        await GoToAgentAsync(o.Page, "fe-dev");

        await Expect(o.Page.GetByTestId("av-log-none")).ToHaveTextAsync("No runner log for this agent (not started by a runner)");
        await RunnerLogStub.PublishLinesAsync(o.Page, "fe-dev", RunnerLogStub.Line(1, "runner: started"));
        await Expect(o.Page.GetByTestId("av-log-line")).ToHaveCountAsync(1);
        await Expect(o.Page.GetByTestId("av-log-none")).ToBeHiddenAsync();
    }

    [Fact]
    public async Task A_server_without_the_endpoint_shows_no_runner_log_too()
    {
        // No stub for the runner log: the real server of this build answers 404 until T-33 lands, an older one always does.
        var project = await board.SeedProjectAsync("av-old-" + Guid.NewGuid().ToString("N")[..6]);
        await new ProjectSeed(board, project).JoinAsync("fe-dev");
        var page = await board.OpenBoardAsync(project);
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");

        await GoToAgentAsync(page, "fe-dev");

        await Expect(page.GetByTestId("av-log-none")).ToBeVisibleAsync();
        await Expect(page.GetByTestId("av-name")).ToHaveTextAsync("fe-dev");
    }

    [Fact]
    public async Task Hostile_log_lines_are_escaped_on_one_line_and_cut_at_2000_characters()
    {
        var o = await OpenAsync();
        o.Log.AddLines(
            "<img src=x onerror=\"window.pwned=1\"> \u001b]0;pwned\a \u001b[31mred\u001b[0m \u202e flipped \u200b zero",
            "two\nlines\r\nin one",
            new string('x', 5000));
        await GoToAgentAsync(o.Page, "fe-dev");
        var lines = o.Page.GetByTestId("av-log-line");
        await Expect(lines).ToHaveCountAsync(3);

        var first = await lines.Nth(0).InnerTextAsync();
        Assert.Contains("<img src=x onerror=", first, StringComparison.Ordinal);
        Assert.Contains("\\u001B", first, StringComparison.Ordinal);
        Assert.Contains("\\u202E", first, StringComparison.Ordinal);
        Assert.Contains("\\u200B", first, StringComparison.Ordinal);
        Assert.DoesNotContain('\u001b', first);
        Assert.DoesNotContain('\u202e', first);
        await Expect(o.Page.GetByTestId("av-log").Locator("img, script")).ToHaveCountAsync(0);
        Assert.Null(await o.Page.EvaluateAsync<object?>("window.pwned"));
        Assert.Equal("two lines in one", await lines.Nth(1).Locator(".log-text").InnerTextAsync());
        var third = await lines.Nth(2).Locator(".log-text").InnerTextAsync();
        Assert.Equal(2001, third.Length);
        Assert.EndsWith("…", third, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_commands_to_follow_the_agent_each_have_a_copy_button()
    {
        var o = await OpenAsync();
        await GoToAgentAsync(o.Page, "fe-dev");

        await Expect(o.Page.GetByTestId("av-cmd-logs")).ToHaveTextAsync("team logs -f fe-dev");
        await Expect(o.Page.GetByTestId("av-cmd-attach")).ToHaveTextAsync("team attach fe-dev");
        await Expect(o.Page.GetByTestId("av-cmd-restart")).ToHaveTextAsync("team restart fe-dev");
        await o.Page.GetByTestId("av-copy-attach").ClickAsync();
        await Expect(o.Page.GetByTestId("av-copy-attach")).ToHaveTextAsync("Copied");
    }

    [Fact]
    public async Task Recent_messages_from_and_to_the_agent_are_listed_and_new_ones_arrive_live()
    {
        var o = await OpenAsync();
        await o.Seed.JoinAsync("be-dev");
        await o.Seed.SendAsync(o.Seed.Human, ["fe-dev"], MessageType.Info, "to fe");
        await o.Seed.SendAsync(o.AgentToken, ["human"], MessageType.Info, "from fe");
        await o.Seed.SendAsync(o.Seed.Human, ["be-dev"], MessageType.Info, "to be only");

        await GoToAgentAsync(o.Page, "fe-dev");

        var messages = o.Page.GetByTestId("av-messages");
        await Expect(messages).ToContainTextAsync("to fe");
        await Expect(messages).ToContainTextAsync("from fe");
        await Expect(messages).Not.ToContainTextAsync("to be only");
        await o.Seed.SendAsync(o.Seed.Human, ["fe-dev"], MessageType.Info, "live one");
        await Expect(messages).ToContainTextAsync("live one", new() { Timeout = 3000 });
    }

    [Fact]
    public async Task Opening_the_view_starts_the_runner_stream_for_that_agent_with_the_board_token()
    {
        var o = await OpenAsync();
        var request = o.Page.WaitForRequestAsync(new Regex(@"/events/stream\?.*include=runner.*agent=fe-dev|/events/stream\?.*agent=fe-dev.*include=runner"));

        await GoToAgentAsync(o.Page, "fe-dev");

        var seen = await request;
        Assert.Equal($"Bearer {o.Project.BoardToken}", seen.Headers["authorization"]);
    }
}
