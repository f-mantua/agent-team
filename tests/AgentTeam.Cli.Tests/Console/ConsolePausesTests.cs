using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Cli.Console.Views;
using AgentTeam.Cli.Console.Views.Dialogs;
using AgentTeam.Runner;
using Microsoft.Extensions.Time.Testing;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using static AgentTeam.Cli.Tests.Console.Headless;

namespace AgentTeam.Cli.Tests.Console;

/// <summary>
/// T-41 round 4: a pause runs only while its question is on screen, and what `y`/`n` wait for belongs to the console, not
/// to one of its screens.
/// </summary>
public sealed class ConsolePausesTests : IDisposable
{
    static readonly DateTimeOffset T0 = new(2026, 12, 28, 7, 0, 0, TimeSpan.Zero);
    static readonly ConsoleView Project = new ConsoleView.Project("p1", ProjectPane.Agents);

    readonly FakeTimeProvider time = new(T0);
    readonly ConsoleModel model = new();
    readonly ScriptedDialogs dialogs = new();
    readonly List<(string QuestionId, bool Yes)> answered = [];
    readonly List<Func<string, Task<bool>>> confirms = [];
    ConsoleHarness? h;

    public ConsolePausesTests()
    {
        model.SetProjects([new KnownProject("p1", "shop", "/w/shop", "http://s", T0)]);
        model.UpdateSnapshot("p1", s => s with
        {
            State = ProjectState.Online,
            Runners = [new RunnerView("p1", "be-dev", new RunnerStatusView(null, DisplayState.Running, null))],
        });
        model.View = Project;
    }

    public void Dispose() => h?.Dispose();

    static PendingQuestion Ask(string id, string request, int minutesAgo = 1) =>
        new("p1", "be-dev", id, "Bash", request, T0.AddMinutes(-minutesAgo), T0.AddMinutes(15 - minutesAgo));

    ScreenActions Actions() => new()
    {
        Navigate = v => model.View = v,
        Dialogs = dialogs,
        Run = (_, _, confirm, _) =>
        {
            confirms.Add(confirm);
            return new TaskCompletionSource<PaletteResult>().Task;
        },
        Answer = (q, yes) =>
        {
            answered.Add((q.QuestionId, yes));
            return Task.FromResult(new ActionResult(true, "Answered."));
        },
    };

    /// <summary>The screen for the model's view; again in the same application after a navigation.</summary>
    ConsoleScreen Show(int width = 140, int height = 40)
    {
        h ??= ConsoleHarness.Create(width, height);
        var screen = ConsoleScreen.For(h.App, model, time, Actions());
        h.Begin(screen);
        return screen;
    }

    string Pump()
    {
        h!.App.TimedEvents!.RunTimers();
        return h.Render();
    }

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

    // ---- the first question changes while it is covered -------------------------------------------------------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_question_that_took_the_first_place_under_a_dialog_is_not_approved_as_the_dialog_closes(bool overview)
    {
        model.View = overview ? ConsoleView.Overview : Project;
        model.SetQuestions([Ask("q1", "Bash: ls", 4), Ask("q2", "Bash: rm -r x")]);
        using var screen = Show();
        time.Advance(TimeSpan.FromSeconds(5));
        dialogs.WhileOpen = () => UnderADialog(screen, () => model.SetQuestions([Ask("q2", "Bash: rm -r x")]));
        screen.HandleKey(new Key('v'));

        screen.HandleKey(Key.Y);
        Assert.Empty(answered);
        time.Advance(ProjectView.NewQuestionPause);
        screen.HandleKey(Key.Y);

        Assert.Equal([("q2", true)], answered);
    }

    [Fact]
    public void A_question_that_came_under_the_help_is_not_approved_as_the_help_closes()
    {
        using var screen = Show();
        screen.HandleKey(new Key('?'));
        model.SetQuestions([Ask("q1", "Bash: rm -r x")]);
        screen.Refresh();
        time.Advance(TimeSpan.FromSeconds(5));
        screen.Refresh();
        screen.HandleKey(new Key('?'));

        screen.HandleKey(Key.Y);
        Assert.Empty(answered);
        time.Advance(ProjectView.NewQuestionPause);
        screen.HandleKey(Key.Y);

        Assert.Equal([("q1", true)], answered);
    }

    [Fact]
    public void A_question_covered_during_its_pause_starts_it_again()
    {
        using var screen = Show();
        model.SetQuestions([Ask("q1", "Bash: rm -r x")]);
        screen.Refresh();
        time.Advance(TimeSpan.FromMilliseconds(300));
        screen.HandleKey(new Key('?'));
        time.Advance(TimeSpan.FromSeconds(5));
        screen.Refresh();
        screen.HandleKey(new Key('?'));

        screen.HandleKey(Key.Y);

        Assert.Empty(answered);
    }

    [Fact]
    public void A_question_that_came_while_the_terminal_was_too_small_is_not_approved_as_it_grows()
    {
        using var screen = Show();
        h!.App.Driver!.SetScreenSize(39, 9);
        model.SetQuestions([Ask("q1", "Bash: rm -r x")]);
        screen.Refresh();
        time.Advance(TimeSpan.FromSeconds(5));
        screen.Refresh();
        h.App.Driver!.SetScreenSize(140, 40);

        screen.HandleKey(Key.Y);

        Assert.Empty(answered);
    }

    [Fact]
    public void A_question_that_did_not_change_under_a_dialog_is_answered_at_once()
    {
        model.SetQuestions([Ask("q1", "Bash: ls")]);
        using var screen = Show();
        dialogs.WhileOpen = () => UnderADialog(screen, () => { });
        screen.HandleKey(new Key('v'));

        screen.HandleKey(Key.Y);

        Assert.Equal([("q1", true)], answered);
    }

    [Fact]
    public void Another_question_on_the_next_screen_is_not_approved_as_the_screen_opens()
    {
        model.View = new ConsoleView.Feed("p1");
        using var feed = Show();
        model.SetQuestions([Ask("q1", "Bash: rm -r x")]);
        feed.HandleKey(Key.Esc);
        Assert.Equal(Project, model.View);
        using var screen = Show();

        screen.HandleKey(Key.Y);

        Assert.Empty(answered);
    }

    // ---- confirmations ----------------------------------------------------------------------------------------------

    [Fact]
    public void A_confirmation_raised_under_a_dialog_is_not_accepted_as_the_dialog_closes()
    {
        model.SetQuestions([Ask("q1", "Bash: ls")]);
        using var screen = Show();
        var results = new List<bool?>();
        dialogs.WhileOpen = () => UnderADialog(screen, () => screen.Ask("Stop be-dev now?", results.Add));
        screen.HandleKey(new Key('v'));

        screen.HandleKey(Key.Y);
        Assert.Empty(results);
        time.Advance(ConsoleScreen.ConfirmationPause);
        screen.HandleKey(Key.Y);

        Assert.Equal([true], results);
        Assert.Empty(answered);
    }

    [Fact]
    public async Task A_command_asks_on_the_screen_that_is_open_now()
    {
        model.SetQuestions([Ask("q1", "Bash: ls")]);
        using var project = Show();
        project.HandleKey(new Key('X'));
        project.HandleKey(new Key('o'));
        using var overview = Show();

        var answer = Assert.Single(confirms)("Stop be-dev now?");
        Assert.Contains("Stop be-dev now?", Pump(), StringComparison.Ordinal);
        overview.HandleKey(Key.Y);
        Assert.False(answer.IsCompleted);
        time.Advance(ConsoleScreen.ConfirmationPause);
        overview.HandleKey(Key.Y);

        Assert.True(await answer.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.Empty(answered);
    }

    [Theory]
    [InlineData(true)] // its question is on screen
    [InlineData(false)] // it asks later
    public async Task A_command_whose_console_is_gone_ends_as_cancelled(bool asked)
    {
        var ct = TestContext.Current.CancellationToken;
        var apps = new HeadlessApps();
        var host = Task.Run(() => new ConsoleHost(model, apps.Create, (app, m) => ConsoleScreen.For(app, m, time, Actions())).Run(ct), ct);
        var app = await Eventually(() => apps.Created.FirstOrDefault(), ct);
        await ScreenWhen(app, s => s.Contains("be-dev", StringComparison.Ordinal), ct);
        Press(app, new Key('X'));
        var confirm = await Eventually(() => confirms.FirstOrDefault(), ct);
        Task<bool>? answer = null;
        if (asked)
        {
            answer = confirm("Stop be-dev now?");
            await ScreenWhen(app, s => s.Contains("Stop be-dev now?", StringComparison.Ordinal), ct);
        }

        Press(app, Key.Q);
        await host.WaitAsync(TimeSpan.FromSeconds(10), ct);
        answer ??= confirm("Stop be-dev now?");

        Assert.False(await answer.WaitAsync(TimeSpan.FromSeconds(10), ct));
    }

    [Fact]
    public async Task Q_pressed_again_during_an_add_agent_run_asks_once()
    {
        model.AddAgentRunning = true;
        var ct = TestContext.Current.CancellationToken;
        var apps = new HeadlessApps();
        var host = Task.Run(() => new ConsoleHost(model, apps.Create).Run(ct), ct);
        var app = await Eventually(() => apps.Created.FirstOrDefault(), ct);
        await ScreenWhen(app, s => s.Contains("AGENTS", StringComparison.Ordinal), ct);

        Press(app, Key.Q);
        Press(app, Key.Q);
        Press(app, Key.Q);
        await ScreenWhen(app, s => s.Contains("quit anyway?", StringComparison.Ordinal), ct);
        await Task.Delay(ConsoleScreen.ConfirmationPause + TimeSpan.FromMilliseconds(50), ct);
        Press(app, Key.N);
        await ScreenWhen(app, s => !s.Contains("quit anyway?", StringComparison.Ordinal), ct);

        Press(app, Key.Q); // it can be asked again
        await ScreenWhen(app, s => s.Contains("quit anyway?", StringComparison.Ordinal), ct);
        await Task.Delay(ConsoleScreen.ConfirmationPause + TimeSpan.FromMilliseconds(50), ct);
        Press(app, Key.Y);
        Assert.Equal(0, await host.WaitAsync(TimeSpan.FromSeconds(10), ct));
    }

    // ---- the overview's list ----------------------------------------------------------------------------------------

    [Fact]
    public void The_overviews_list_scrolls_with_the_selection_and_keeps_the_projects_on_screen()
    {
        model.View = ConsoleView.Overview;
        model.SetQuestions([.. Enumerable.Range(1, 40).Select(i => Ask($"q{i}", $"Bash: command-{i:00}", 14))]);
        using var screen = Show(100, 24);
        Assert.Contains("command-01", h!.Render(), StringComparison.Ordinal);
        for (var i = 0; i < 39; i++)
        {
            screen.HandleKey(Key.CursorDown);
            var row = h.Render().Split('\n').Single(l => l.Contains($"command-{i + 2:00}", StringComparison.Ordinal));
            Assert.Contains("> ", row, StringComparison.Ordinal);
        }
        Assert.Contains("Pending questions (40)", h.Render(), StringComparison.Ordinal);
        Assert.Contains("shop  online", h.Render(), StringComparison.Ordinal);

        screen.HandleKey(Key.Y);

        Assert.Equal([("q40", true)], answered); // whole and on screen, chosen by hand
    }

    /// <summary>Round 5: long rows above wrapped and pushed the selected one off the screen, where `y` still approved it.</summary>
    [Theory]
    [InlineData(80, 24, 3, 1)]
    [InlineData(80, 24, 12, 6)]
    [InlineData(80, 12, 3, 1)]
    [InlineData(80, 12, 6, 6)]
    [InlineData(60, 15, 3, 1)]
    [InlineData(60, 15, 12, 6)]
    public void A_yes_below_long_rows_approves_only_what_is_on_screen(int width, int height, int longRows, int projects)
    {
        model.SetProjects([.. Enumerable.Range(1, projects).Select(i => new KnownProject($"p{i}", $"shop{i}", $"/w/shop{i}", "http://s", T0))]);
        model.View = ConsoleView.Overview;
        var wide = string.Concat(Enumerable.Repeat("echo words ", 40));
        model.SetQuestions([.. Enumerable.Range(1, longRows).Select(i => Ask($"q{i}", wide, 5)), Ask("last", "rm -r x")]);
        using var screen = Show(width, height);
        for (var i = 0; i < longRows; i++)
        {
            screen.HandleKey(Key.CursorDown);
        }
        time.Advance(TimeSpan.FromSeconds(2));
        screen.Refresh();
        var row = h!.Render().Split('\n').SingleOrDefault(l => l.Contains("> ", StringComparison.Ordinal));

        screen.HandleKey(Key.Y);

        Assert.Contains("rm -r x", row, StringComparison.Ordinal);
        Assert.Equal([("last", true)], answered);
        screen.HandleKey(Key.CursorUp);
        Assert.Contains("…", h.Render().Split('\n').Single(l => l.Contains("> ", StringComparison.Ordinal)), StringComparison.Ordinal);
        screen.HandleKey(Key.Y); // cut: opened whole, not approved
        Assert.Single(answered);
        Assert.Equal(wide, dialogs.Shown[^1].Text);
    }

    /// <summary>The arrow was pressed for the list as it was; whatever is selected now has not been read as such.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the poll has drawn the new list just before the key
    public void An_arrow_after_the_selected_question_went_away_does_not_skip_the_pause(bool drawn)
    {
        model.View = ConsoleView.Overview;
        model.SetQuestions([Ask("q1", "Bash: ls", 4), Ask("q2", "Bash: rm -r x", 3), Ask("q3", "Bash: rm -r y", 2)]);
        using var screen = Show();
        time.Advance(TimeSpan.FromSeconds(5));
        model.SetQuestions([Ask("q2", "Bash: rm -r x", 3), Ask("q3", "Bash: rm -r y", 2)]);
        if (drawn)
        {
            screen.Refresh();
        }
        screen.HandleKey(Key.CursorDown);
        var selected = model.Selection.Get(OverviewView.QuestionList);
        Assert.Equal(drawn ? "q3" : "q2", selected); // from q1, down is q2

        screen.HandleKey(Key.Y);
        Assert.Empty(answered);
        time.Advance(ProjectView.NewQuestionPause);
        screen.HandleKey(Key.Y);

        Assert.Equal([(selected!, true)], answered);
    }

    [Fact]
    public void An_arrow_to_a_question_that_has_just_arrived_does_not_skip_the_pause()
    {
        model.View = ConsoleView.Overview;
        model.SetQuestions([Ask("q1", "Bash: ls", 4)]);
        using var screen = Show();
        time.Advance(TimeSpan.FromSeconds(5));
        model.SetQuestions([Ask("q1", "Bash: ls", 4), Ask("q2", "Bash: rm -r x")]);
        screen.Refresh();
        time.Advance(TimeSpan.FromSeconds(0.1));
        screen.HandleKey(Key.CursorDown);

        screen.HandleKey(Key.Y);
        Assert.Empty(answered);
        time.Advance(ProjectView.NewQuestionPause);
        screen.HandleKey(Key.Y);

        Assert.Equal([("q2", true)], answered);
    }
}
