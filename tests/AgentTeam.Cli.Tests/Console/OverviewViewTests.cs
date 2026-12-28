using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Cli.Console.Views;
using AgentTeam.Runner;
using Microsoft.Extensions.Time.Testing;
using Terminal.Gui.Input;
using Terminal.Gui.Views;

namespace AgentTeam.Cli.Tests.Console;

/// <summary>006 T019: the all-projects overview, headless (contracts/console-ui.md).</summary>
public sealed class OverviewViewTests : IDisposable
{
    static readonly DateTimeOffset T0 = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);

    readonly ConsoleHarness h = ConsoleHarness.Create(100, 30);
    readonly FakeTimeProvider time = new(T0);
    readonly ConsoleModel model = new();
    readonly List<(string QuestionId, bool Yes)> answered = [];
    ActionResult reply = new(true, "Answered yes to be-dev (Bash).");

    public void Dispose() => h.Dispose();

    static RunnerView Row(string pid, string agent, DisplayState display) =>
        new(pid, agent, new RunnerStatusView(null, display, null));

    void TwoProjectsWithQuestions()
    {
        model.SetProjects([new KnownProject("p1", "shop", "/w/shop", "http://s", T0), new KnownProject("p2", "api", "/w/api", "http://s", T0)]);
        model.UpdateSnapshot("p1", s => s with
        {
            State = ProjectState.Online,
            Runners = [Row("p1", "be-dev", DisplayState.Permission), Row("p1", "fe-dev", DisplayState.Waiting)],
        });
        model.UpdateSnapshot("p2", s => s with { State = ProjectState.Online, Runners = [Row("p2", "qa", DisplayState.Permission)] });
        model.SetQuestions([
            new PendingQuestion("p1", "be-dev", "q1", "Bash", "dotnet test", T0.AddMinutes(-2), T0.AddMinutes(13)),
            new PendingQuestion("p2", "qa", "q2", "Edit", null, T0.AddMinutes(-1), T0.AddMinutes(14).AddSeconds(30)),
        ]);
    }

    OverviewView View()
    {
        var view = new OverviewView(h.App, model, time, (q, yes) =>
        {
            answered.Add((q.QuestionId, yes));
            return Task.FromResult(reply);
        });
        h.Begin(view);
        return view;
    }

    static string[] Lines(string screen) => screen.Split('\n');

    [Fact]
    public void Questions_are_on_top_with_project_agent_tool_request_and_time_left_then_one_block_per_project()
    {
        TwoProjectsWithQuestions();
        using var view = View();

        var screen = h.Render();

        var q1 = Array.FindIndex(Lines(screen), l => l.Contains("shop · be-dev · Bash · dotnet test · 13m left", StringComparison.Ordinal));
        var q2 = Array.FindIndex(Lines(screen), l => l.Contains("api · qa · Edit · … · 14m left", StringComparison.Ordinal));
        var shop = Array.FindIndex(Lines(screen), l => l.Contains("shop  online", StringComparison.Ordinal));
        var api = Array.FindIndex(Lines(screen), l => l.Contains("api  online", StringComparison.Ordinal));
        Assert.True(q1 >= 0 && q2 > q1 && shop > q2 && api > shop, screen);
        Assert.Contains("be-dev [permission]", screen, StringComparison.Ordinal);
        Assert.Contains("fe-dev [waiting]", screen, StringComparison.Ordinal);
        Assert.Contains("qa [permission]", screen, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_questions_or_projects_it_says_so()
    {
        using var view = View();

        var screen = h.Render();

        Assert.Contains("No pending questions.", screen, StringComparison.Ordinal);
        Assert.Contains("No projects yet.", screen, StringComparison.Ordinal);
        Assert.Contains("team console --add <folder>", screen, StringComparison.Ordinal);
    }

    [Fact]
    public void Arrows_move_the_selection_and_y_answers_the_selected_question()
    {
        TwoProjectsWithQuestions();
        model.SetRequest("q2", "Edit: src/app.ts");
        using var view = View();

        Assert.True(view.HandleKey(Key.CursorDown));
        Assert.True(view.HandleKey(Key.Y));
        h.Render();

        Assert.Equal([("q2", true)], answered);
        Assert.Equal("q2", model.Selection.Get(OverviewView.QuestionList));
        var selected = Lines(h.Render()).Single(l => l.Contains("api · qa", StringComparison.Ordinal));
        Assert.Contains("> ", selected, StringComparison.Ordinal);
    }

    [Fact]
    public void N_answers_no_and_the_result_shows_in_the_status_line_for_5_seconds()
    {
        TwoProjectsWithQuestions();
        reply = new ActionResult(true, "Answered no to be-dev (Bash).");
        using var view = View();

        view.HandleKey(Key.N);

        Assert.Equal([("q1", false)], answered);
        Assert.Contains("Answered no to be-dev (Bash).", h.Render(), StringComparison.Ordinal);
        time.Advance(TimeSpan.FromSeconds(4));
        view.Refresh();
        Assert.Contains("Answered no to be-dev (Bash).", h.Render(), StringComparison.Ordinal);
        time.Advance(TimeSpan.FromSeconds(1));
        view.Refresh();
        Assert.DoesNotContain("Answered no", h.Render(), StringComparison.Ordinal);
    }

    [Fact]
    public void Answer_keys_do_nothing_for_a_project_that_is_offline()
    {
        TwoProjectsWithQuestions();
        model.UpdateSnapshot("p1", s => s with { State = ProjectState.Offline });
        using var view = View();

        view.HandleKey(Key.Y);

        Assert.Empty(answered);
        Assert.Contains("server offline", h.Render(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_selection_follows_its_question_when_an_older_one_goes()
    {
        TwoProjectsWithQuestions();
        model.SetRequest("q2", "Edit: src/app.ts");
        using var view = View();
        view.HandleKey(Key.CursorDown);

        model.SetQuestions([model.Questions[1]]);
        view.Refresh();
        view.HandleKey(Key.Y);

        Assert.Equal([("q2", true)], answered);
    }

    [Fact]
    public void Question_mark_shows_the_keys_available()
    {
        using var view = View();

        view.HandleKey(new Key('?'));

        var screen = h.Render();
        Assert.Contains("y / n", screen, StringComparison.Ordinal);
        Assert.Contains("quit", screen, StringComparison.Ordinal);
        Assert.Contains("command palette", screen, StringComparison.Ordinal);
    }

    /// <summary>pr-reviewer, 006 finding 4: y or n must never decide a permission the screen is not showing.</summary>
    [Theory]
    [InlineData("y")]
    [InlineData("n")]
    public void While_the_help_is_shown_answer_keys_do_nothing_and_the_help_stays(string key)
    {
        TwoProjectsWithQuestions();
        using var view = View();
        view.HandleKey(new Key('?'));

        view.HandleKey(key == "y" ? Key.Y : Key.N);

        Assert.Empty(answered);
        Assert.Contains("command palette", h.Render(), StringComparison.Ordinal);
        view.HandleKey(Key.Esc);
        Assert.DoesNotContain("command palette", h.Render(), StringComparison.Ordinal);
        view.HandleKey(Key.Y);
        Assert.Equal([("q1", true)], answered);
    }

    [Fact]
    public void While_the_terminal_is_too_small_answer_and_other_keys_do_nothing()
    {
        TwoProjectsWithQuestions();
        using var view = View();
        h.App.Driver!.SetScreenSize(39, 9);
        view.Refresh();
        Assert.Contains(ConsoleScreen.TooSmallText, h.Render(), StringComparison.Ordinal);

        view.HandleKey(Key.Y);
        view.HandleKey(Key.N);
        view.HandleKey(new Key('F'));

        Assert.Empty(answered);
        h.App.Driver!.SetScreenSize(100, 30);
        view.Refresh();
        view.HandleKey(Key.Y);
        Assert.Equal([("q1", true)], answered);
    }

    /// <summary>Round 2 (tester, pr-reviewer): a confirmation asked before a resize must not be answerable while it is not shown.</summary>
    [Fact]
    public void A_pending_confirmation_cannot_be_answered_while_the_terminal_is_too_small()
    {
        using var view = View();
        var results = new List<bool?>();
        view.Ask("Start with wider permissions? qa: permissions edits", results.Add);
        h.App.Driver!.SetScreenSize(39, 9);
        view.Refresh();

        view.HandleKey(Key.Y);
        view.HandleKey(Key.N);

        Assert.Empty(results);
        h.App.Driver!.SetScreenSize(100, 30);
        view.Refresh();
        time.Advance(ConsoleScreen.ConfirmationPause);
        view.HandleKey(Key.Y);
        Assert.Equal([true], results);
    }

    [Fact]
    public void Yes_and_v_wait_for_the_request_and_v_opens_the_selected_one()
    {
        TwoProjectsWithQuestions();
        var dialogs = new ScriptedDialogs();
        using var view = ConsoleScreen.For(h.App, model, time, new ScreenActions
        {
            Navigate = v => model.View = v,
            Dialogs = dialogs,
            Answer = (q, yes) =>
            {
                answered.Add((q.QuestionId, yes));
                return Task.FromResult(reply);
            },
        });
        h.Begin(view);
        view.HandleKey(Key.CursorDown); // q2: no request yet

        view.HandleKey(Key.Y);
        Assert.Contains("loading request", h.Render(), StringComparison.Ordinal);
        view.HandleKey(new Key('v'));
        Assert.Empty(answered);
        Assert.Empty(dialogs.Shown);
        view.HandleKey(Key.N);
        Assert.Equal([("q2", false)], answered);

        view.HandleKey(Key.CursorUp);
        view.HandleKey(new Key('v'));
        Assert.Equal("dotnet test", Assert.Single(dialogs.Shown).Text);

        // A request wider than the screen: y opens it, and only a y there approves it.
        var wide = "git status && " + new string('x', 100) + " && rm -rf important";
        model.SetRequest("q1", wide);
        view.Refresh();
        view.HandleKey(Key.Y);
        Assert.Equal(wide, dialogs.Shown[^1].Text);
        Assert.Equal([("q2", false)], answered);
        dialogs.RequestAnswers.Enqueue(true);
        view.HandleKey(Key.Y);
        Assert.Equal([("q2", false), ("q1", true)], answered);
    }

    [Fact]
    public void Esc_still_cancels_a_pending_confirmation_while_the_terminal_is_too_small()
    {
        using var view = View();
        var results = new List<bool?>();
        view.Ask("Start with wider permissions?", results.Add);
        h.App.Driver!.SetScreenSize(39, 9);
        view.Refresh();

        view.HandleKey(Key.Esc);

        Assert.Equal([(bool?)null], results);
    }

    [Fact]
    public void Keys_are_ignored_while_a_text_field_has_focus()
    {
        TwoProjectsWithQuestions();
        using var view = View();
        var field = new TextField { Width = 10 };
        view.Add(field);
        field.SetFocus();

        Assert.False(view.HandleKey(Key.Y));
        Assert.Empty(answered);
    }

    [Fact]
    public void Agent_names_and_requests_are_escaped()
    {
        model.SetProjects([new KnownProject("p1", "shop" + (char)0x1b + "[31m", "/w/shop", "http://s", T0)]);
        using var view = View();

        var screen = h.Render();

        Assert.DoesNotContain((char)0x1b, screen);
        Assert.Contains("[31m", screen, StringComparison.Ordinal);
    }
}
