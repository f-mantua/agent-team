using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Cli.Console.Views;
using AgentTeam.Cli.Console.Views.Dialogs;
using AgentTeam.Contracts;
using AgentTeam.Runner;
using Microsoft.Extensions.Time.Testing;
using Terminal.Gui.Input;

namespace AgentTeam.Cli.Tests.Console;

/// <summary>010 T024, T026: a lead's approvals in their undo window with the block key, and the leads' answers in the feed.</summary>
public sealed class LeadApprovalTests : IDisposable
{
    static readonly DateTimeOffset T0 = new(2026, 12, 29, 10, 0, 0, TimeSpan.Zero);
    static readonly ConsoleView Project = new ConsoleView.Project("p1", ProjectPane.Agents);

    readonly FakeTimeProvider time = new(T0);
    readonly ConsoleModel model = new();
    readonly ScriptedDialogs dialogs = new();
    readonly List<string> blocked = [];
    readonly List<(string QuestionId, bool Yes)> answered = [];
    Func<Task<ActionResult>> reply = () => Task.FromResult(new ActionResult(true, "Blocked be-dev: the action will not run."));
    ConsoleHarness? h;

    public LeadApprovalTests()
    {
        model.SetProjects([new KnownProject("p1", "shop", "/w/shop", "http://s", T0), new KnownProject("p2", "api", "/w/api", "http://s", T0)]);
        foreach (var id in new[] { "p1", "p2" })
        {
            model.UpdateSnapshot(id, s => s with
            {
                State = ProjectState.Online,
                Runners = [.. new[] { "be-dev", "fe-dev", "tester" }.Select(a => Row(id, a, DisplayState.Running))],
            });
        }
        model.View = Project;
    }

    public void Dispose() => h?.Dispose();

    static RunnerView Row(string project, string agent, DisplayState display, string? phase = null) =>
        new(project, agent, new RunnerStatusView(null, display, null, PermissionPhase: phase));

    static PermissionDto Undo(string id, string agent = "be-dev", int seconds = 24, string command = "make all", string reason = "part of the task") => new()
    {
        Id = id, Agent = agent + "@default", Tool = "Bash", Request = $"tool \"Bash\", input command=\"{command}\", in \"/w\"", RouteReason = "not in the rules",
        State = PermissionState.Undo, UndoUntil = T0.AddSeconds(seconds), CreatedAt = T0.AddMinutes(-1),
        Answers = [new PermissionAnswerDto("architect@default", PermissionVerdict.Approve, reason, T0.AddSeconds(-6))],
    };

    static PermissionDto Closed(PermissionDto p, PermissionState state, string? message = null) =>
        p with { State = state, Message = message, ClosedAt = T0 };

    void Permissions(params PermissionDto[] list) => model.UpdateSnapshot("p1", s => s with { Permissions = list });

    static PendingQuestion Ask(string id, string agent, string request) => new("p1", agent, id, "Bash", request, T0.AddMinutes(-1), T0.AddMinutes(14));

    ConsoleScreen Show(int width = 140, int height = 40)
    {
        h?.Dispose();
        h = ConsoleHarness.Create(width, height);
        var screen = ConsoleScreen.For(h.App, model, time, new ScreenActions
        {
            Navigate = v => model.View = v,
            Dialogs = dialogs,
            Answer = (q, yes) =>
            {
                answered.Add((q.QuestionId, yes));
                return Task.FromResult(new ActionResult(true, "Answered."));
            },
            Block = window =>
            {
                blocked.Add(window.Permission.Id);
                return reply();
            },
        });
        h.Begin(screen);
        return screen;
    }

    string Screen()
    {
        var text = h!.Render();
        TestContext.Current.TestOutputHelper?.WriteLine(text);
        return text;
    }

    string[] Rows() => Screen().Split('\n');

    static int Line(string[] rows, string part) => Array.FindIndex(rows, l => l.Contains(part, StringComparison.Ordinal));

    // ---- the project screen ----------------------------------------------------------------------------------------

    [Theory]
    [InlineData(140, 40)]
    [InlineData(80, 24)]
    [InlineData(60, 30)]
    public void The_project_shows_action_lead_reason_time_left_and_the_key_after_the_questions(int width, int height)
    {
        Permissions(Undo("w1", command: "make"));
        model.SetQuestions([Ask("q1", "fe-dev", "Bash: git push")]);
        using var screen = Show(width, height);

        var rows = Rows();

        var title = Line(rows, "LEAD APPROVED (1)");
        Assert.True(title > Line(rows, "[y] yes"), "after the questions");
        Assert.Contains(rows, l => l.Contains("FOR YOU (1)", StringComparison.Ordinal)); // only the human's own count
        Assert.True(Line(rows, "be-dev: \"Bash\"") > title);
        Assert.True(Line(rows, "architect: part") > title);
        Assert.True(Line(rows, "[b] block · 0:24") > title);
    }

    [Fact]
    public void Without_a_window_there_is_no_box_and_the_key_blocks_nothing()
    {
        Permissions(Closed(Undo("w1"), PermissionState.Allowed));
        using var screen = Show();
        Assert.DoesNotContain("LEAD APPROVED", Screen(), StringComparison.Ordinal);

        Assert.True(screen.HandleKey(new Key('b')));

        Assert.Empty(blocked);
        Assert.Contains("No lead approval to block", Screen(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_time_left_counts_down_and_the_key_works_until_the_server_closes_the_window()
    {
        Permissions(Undo("w1"));
        using var screen = Show();
        time.Advance(TimeSpan.FromSeconds(20));
        screen.Refresh();
        Assert.Contains("[b] block · 0:04", Screen(), StringComparison.Ordinal);

        time.Advance(TimeSpan.FromSeconds(5)); // the action runs only when the agent asks again
        screen.Refresh();
        Assert.Contains("[b] block · ending", Screen(), StringComparison.Ordinal);
        screen.HandleKey(new Key('b'));

        Assert.Equal(["w1"], blocked);
        Assert.Contains("Blocked be-dev", Screen(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_key_blocks_the_one_that_ends_first_and_a_double_press_does_not_reach_the_next()
    {
        Permissions(Undo("w1", "be-dev", seconds: 60), Undo("w2", "tester", seconds: 20));
        using var screen = Show();
        Assert.Contains("tester: \"Bash\"", Screen(), StringComparison.Ordinal);
        Assert.Contains("then: be-dev", Screen(), StringComparison.Ordinal);

        screen.HandleKey(new Key('b'));
        screen.HandleKey(new Key('b'));
        Assert.Equal(["w2"], blocked);
        Assert.Contains("be-dev: \"Bash\"", Screen(), StringComparison.Ordinal);
        time.Advance(ProjectView.NewQuestionPause);
        screen.HandleKey(new Key('b'));

        Assert.Equal(["w2", "w1"], blocked);
    }

    [Fact]
    public void One_that_takes_the_place_of_another_is_not_blocked_for_one_second()
    {
        Permissions(Undo("w1"), Undo("w2", "tester", seconds: 60));
        using var screen = Show();

        Permissions(Closed(Undo("w1"), PermissionState.Allowed), Undo("w2", "tester", seconds: 60));
        screen.Refresh();
        screen.HandleKey(new Key('b'));

        Assert.Empty(blocked);
        Assert.Contains("just taken its place", Screen(), StringComparison.Ordinal);
    }

    // ---- the pause of `b` runs only while the list is on screen (slice 3 review, round 1) -----------------------------

    /// <summary>`b` at once does nothing and says why; after a second on screen it blocks <paramref name="id"/>.</summary>
    void BlocksOnlyAfterThePause(ConsoleScreen screen, string id)
    {
        screen.HandleKey(new Key('b'));
        Assert.Empty(blocked);
        Assert.Contains("just taken its place", Screen(), StringComparison.Ordinal);
        time.Advance(ProjectView.NewQuestionPause);
        screen.HandleKey(new Key('b'));
        Assert.Equal([id], blocked);
    }

    void SecondTakesThePlaceOfFirst() =>
        Permissions(Closed(Undo("w1"), PermissionState.Allowed), Undo("w2", "tester", seconds: 60));

    /// <summary>A real dialog is open for 5 seconds; <paramref name="change"/> happens under it, with the polls going on.</summary>
    void UnderADialog(ConsoleScreen screen, Action change)
    {
        using var dialog = new TextDialog("a text", "words");
        var session = h!.Begin(dialog);
        change();
        screen.Refresh();
        time.Advance(TimeSpan.FromSeconds(5));
        screen.Refresh();
        h.App.End(session);
    }

    [Fact]
    public void One_that_took_the_first_place_under_the_help_is_not_blocked_as_the_help_closes()
    {
        Permissions(Undo("w1"), Undo("w2", "tester", seconds: 60));
        using var screen = Show();
        screen.HandleKey(new Key('?'));
        SecondTakesThePlaceOfFirst();
        screen.Refresh();
        time.Advance(TimeSpan.FromSeconds(2));
        screen.Refresh();
        screen.HandleKey(new Key('?'));

        BlocksOnlyAfterThePause(screen, "w2");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void One_that_took_the_first_place_under_a_dialog_is_not_blocked_as_the_dialog_closes(bool overview)
    {
        model.View = overview ? ConsoleView.Overview : Project;
        Permissions(Undo("w1"), Undo("w2", "tester", seconds: 60));
        using var screen = Show();
        dialogs.WhileOpen = () => UnderADialog(screen, SecondTakesThePlaceOfFirst);
        screen.HandleKey(new Key('v'));

        BlocksOnlyAfterThePause(screen, "w2");
    }

    [Fact]
    public void One_that_took_the_first_place_while_another_screen_was_open_is_not_blocked_on_the_way_back()
    {
        Permissions(Undo("w1"), Undo("w2", "tester", seconds: 60));
        using (Show())
        {
        }
        model.View = new ConsoleView.Feed("p1");
        using (var feed = Show())
        {
            SecondTakesThePlaceOfFirst();
            feed.Refresh();
            time.Advance(TimeSpan.FromSeconds(5));
            feed.Refresh();
        }
        model.View = Project;
        using var screen = Show();

        BlocksOnlyAfterThePause(screen, "w2");
    }

    [Fact]
    public void A_pause_that_was_covered_starts_again()
    {
        Permissions(Undo("w1"), Undo("w2", "tester", seconds: 60));
        using var screen = Show();
        SecondTakesThePlaceOfFirst();
        screen.Refresh();
        time.Advance(TimeSpan.FromMilliseconds(300));
        screen.HandleKey(new Key('?'));
        time.Advance(TimeSpan.FromSeconds(5));
        screen.Refresh();
        screen.HandleKey(new Key('?'));

        BlocksOnlyAfterThePause(screen, "w2");
    }

    [Fact]
    public void One_that_took_the_first_place_since_the_last_redraw_is_not_blocked()
    {
        Permissions(Undo("w1"), Undo("w2", "tester", seconds: 60));
        using var screen = Show();
        SecondTakesThePlaceOfFirst();

        BlocksOnlyAfterThePause(screen, "w2");
    }

    [Fact]
    public void One_that_did_not_change_under_a_dialog_is_blocked_at_once()
    {
        Permissions(Undo("w1"));
        using var screen = Show();
        dialogs.WhileOpen = () => UnderADialog(screen, () => { });
        screen.HandleKey(new Key('v'));

        screen.HandleKey(new Key('b'));

        Assert.Equal(["w1"], blocked);
    }

    [Fact]
    public void A_block_that_fails_says_why_and_the_window_is_there_again()
    {
        reply = () => Task.FromResult(new ActionResult(false, "Not blocked: no connection."));
        Permissions(Undo("w1"));
        using var screen = Show();

        screen.HandleKey(new Key('b'));

        Assert.Contains("Not blocked: no connection.", Screen(), StringComparison.Ordinal);
        Assert.Contains("LEAD APPROVED (1)", Screen(), StringComparison.Ordinal);
    }

    [Fact]
    public void Y_and_n_do_not_touch_a_window_and_b_does_not_answer_a_question()
    {
        Permissions(Undo("w1"));
        using (var screen = Show())
        {
            screen.HandleKey(Key.Y);
            screen.HandleKey(Key.N);
        }
        Assert.Empty(blocked);
        Permissions();
        model.SetQuestions([Ask("q1", "fe-dev", "Bash: git push")]);
        using var other = Show();

        other.HandleKey(new Key('b'));

        Assert.Empty(answered);
    }

    [Fact]
    public void Under_the_help_the_key_does_nothing()
    {
        Permissions(Undo("w1"));
        using var screen = Show();
        screen.HandleKey(new Key('?'));

        screen.HandleKey(new Key('b'));

        Assert.Empty(blocked);
        Assert.Contains("block", HelpView.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void An_offline_project_blocks_nothing_and_forgets_a_window_that_is_over()
    {
        Permissions(Undo("w1"));
        model.UpdateSnapshot("p1", s => s with { State = ProjectState.Offline });
        using var screen = Show();

        screen.HandleKey(new Key('b'));
        Assert.Empty(blocked);
        Assert.Contains("is offline", Screen(), StringComparison.Ordinal);
        time.Advance(TimeSpan.FromSeconds(25));
        screen.Refresh();

        Assert.DoesNotContain("LEAD APPROVED", Screen(), StringComparison.Ordinal); // nobody here knows how it ended
    }

    [Fact]
    public void V_opens_the_whole_approval_when_no_question_waits()
    {
        Permissions(Undo("w1", command: new string('x', 400) + " THE-END", reason: "because of the build"));
        using var screen = Show();
        Assert.Contains("[v] view request", Screen(), StringComparison.Ordinal);

        screen.HandleKey(new Key('v'));

        var (title, text) = Assert.Single(dialogs.Shown);
        Assert.Contains("be-dev", title, StringComparison.Ordinal);
        Assert.Contains("THE-END", text, StringComparison.Ordinal);
        Assert.Contains("because of the build", text, StringComparison.Ordinal);
        Assert.Contains("not in the rules", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(80, 10)]
    [InlineData(40, 10)]
    [InlineData(80, 14)]
    [InlineData(140, 16)]
    public void On_a_low_terminal_the_key_is_still_on_screen_with_a_question_above(int width, int height)
    {
        Permissions(Undo("w1"));
        model.SetQuestions([Ask("q1", "fe-dev", "Bash: git push " + new string('x', 200))]);
        foreach (var view in new[] { Project, ConsoleView.Overview })
        {
            model.View = view;
            using var screen = Show(width, height);

            var rows = Rows();

            Assert.True(Line(rows, "[b] ") > 0);
            Assert.Contains(rows, l => l.Contains("fe-dev", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void The_state_of_an_agent_says_who_its_request_is_with()
    {
        Permissions(Undo("w1", "tester"));
        model.UpdateSnapshot("p1", s => s with
        {
            Runners = [Row("p1", "be-dev", DisplayState.Permission, "lead"), Row("p1", "fe-dev", DisplayState.Permission, "human"),
                Row("p1", "tester", DisplayState.Permission, "undo"), Row("p1", "old", DisplayState.Permission)],
        });
        using var screen = Show();
        screen.HandleKey(new Key('3'));
        var rows = Rows();

        Assert.Contains("lead", rows.First(l => l.Contains("1 ● be-dev", StringComparison.Ordinal))[..31], StringComparison.Ordinal);
        Assert.Contains("ask", rows.First(l => l.Contains("2 ● fe-dev", StringComparison.Ordinal))[..31], StringComparison.Ordinal);
        Assert.Contains("undo", rows.First(l => l.Contains("3 ● tester", StringComparison.Ordinal))[..31], StringComparison.Ordinal);
        Assert.Contains("ask", rows.First(l => l.Contains("4 ● old", StringComparison.Ordinal))[..31], StringComparison.Ordinal);
        Assert.Contains(rows, l => l.Contains("permission (undo 0:24)", StringComparison.Ordinal));
    }

    // ---- the overview ----------------------------------------------------------------------------------------------

    [Fact]
    public void The_overview_lists_the_windows_of_every_project_after_the_questions_and_blocks_the_first()
    {
        Permissions(Undo("w1", seconds: 50));
        model.UpdateSnapshot("p2", s => s with { Permissions = [Undo("w2", "tester", seconds: 15, reason: "the tests need it")] });
        model.SetQuestions([Ask("q1", "fe-dev", "Bash: git push")]);
        model.View = ConsoleView.Overview;
        using var screen = Show();

        var rows = Rows();

        var question = Line(rows, "shop · fe-dev · Bash");
        var first = Line(rows, "[b] 0:15 · api · tester: \"Bash\", input command=\"make all\"");
        var second = Line(rows, "0:50 · shop · be-dev: \"Bash\"");
        Assert.True(question > 0 && first > question && second > first && Line(rows, "shop  online") > second);
        Assert.Contains("architect: the tests need it", rows[first + 1], StringComparison.Ordinal);
        screen.HandleKey(new Key('b'));

        Assert.Equal(["w2"], blocked);
        Assert.Empty(answered);
    }

    // ---- the feed --------------------------------------------------------------------------------------------------

    static MessageDto Msg(string id, string body, int seconds) => new()
    {
        Id = id, ProjectId = "p1", From = "be-dev", To = ["human"], Type = MessageType.Info, Thread = "t", Body = body, CreatedAt = T0.AddSeconds(seconds),
    };

    [Fact]
    public void The_feed_has_lead_answers_and_blocks_among_the_messages_in_time_order_with_their_outcome()
    {
        var approved = Undo("w1");
        var block = approved with { Answers = [.. approved.Answers, new PermissionAnswerDto("human@default", PermissionVerdict.Block, "not now", T0.AddSeconds(4))] };
        var denied = Undo("w2", "tester") with
        {
            Answers = [new PermissionAnswerDto("architect@default", PermissionVerdict.Deny, "use the script", T0.AddSeconds(8))],
        };
        var passed = Undo("w3", "fe-dev") with
        {
            QuestionId = "q3",
            Answers =
            [
                new PermissionAnswerDto("architect@default", PermissionVerdict.Escalate, "not mine to say", T0.AddSeconds(10)),
                new PermissionAnswerDto("human", PermissionVerdict.Approve, null, T0.AddSeconds(12)), // its message is in the feed
            ],
        };
        Permissions(Closed(block, PermissionState.Blocked), Closed(denied, PermissionState.Denied), Closed(passed, PermissionState.Allowed));
        model.UpdateSnapshot("p1", s => s with { Feed = [Msg("m1", "before", -30), Msg("m2", "between", 0), Msg("m3", "after", 20)] });
        model.View = new ConsoleView.Feed("p1");
        using var screen = Show();

        var rows = Rows();

        string[] expected =
        [
            "human: before",
            "architect approved be-dev [blocked]: part of the task · \"Bash\", input command=\"make all\"",
            "human: between",
            "human blocked be-dev: not now · \"Bash\"",
            "architect denied tester: use the script",
            "architect passed fe-dev to human [allowed]: not mine to say",
            "human: after",
        ];
        var at = expected.Select(e => Line(rows, e)).ToList();
        Assert.DoesNotContain(-1, at);
        Assert.Equal(Enumerable.Range(at[0], expected.Length), at); // nothing else in between
    }

    [Fact]
    public void An_approval_whose_window_is_open_is_not_run_yet_and_enter_opens_the_whole_request()
    {
        Permissions(Undo("w1", command: new string('x', 400) + " THE-END"));
        model.View = new ConsoleView.Feed("p1");
        using var screen = Show();
        Assert.Contains("architect approved be-dev [not run yet]: part of the task", Screen(), StringComparison.Ordinal);

        screen.HandleKey(Key.Enter);

        Assert.Contains("THE-END", Assert.Single(dialogs.Shown).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Hostile_text_of_a_request_or_a_reason_is_escaped_everywhere()
    {
        const string hostile = "\u001b]0;pwned\a\u202Eevil";
        Permissions(Undo("w1", "be" + hostile, command: hostile, reason: hostile));
        foreach (var view in new[] { Project, ConsoleView.Overview, new ConsoleView.Feed("p1") })
        {
            model.View = view;
            using var screen = Show(200, 40);
            screen.HandleKey(new Key('v'));
            screen.HandleKey(Key.Enter);

            var all = Screen() + string.Concat(dialogs.Shown.Select(s => s.Title + s.Text));

            Assert.Contains("pwned", all, StringComparison.Ordinal);
            Assert.DoesNotContain('\u001b', all);
            Assert.DoesNotContain('\a', all);
            Assert.DoesNotContain('\u202E', all);
        }
    }
}
