using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Cli.Console.Views;
using AgentTeam.Cli.Console.Views.Dialogs;
using Microsoft.Extensions.Time.Testing;
using Terminal.Gui.Input;

namespace AgentTeam.Cli.Tests.Console;

/// <summary>006 T039: the forms, the palette dialog and the help, headless.</summary>
public sealed class DialogTests : IDisposable
{
    static readonly DateTimeOffset T0 = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);

    readonly ConsoleHarness h = ConsoleHarness.Create(100, 30);
    readonly ConsoleModel model = new();

    public void Dispose() => h.Dispose();

    static readonly FormField[] Fields =
    [
        new("title", "Title", Required: true),
        new("assignee", "Assign to", Initial: "fe-dev"),
    ];

    [Fact]
    public void A_form_shows_its_labels_marks_required_fields_and_starts_with_the_initial_values()
    {
        using var form = new FormDialog("Add a task", Fields);
        h.Begin(form);

        var text = h.Render();

        Assert.Contains("Add a task", text, StringComparison.Ordinal);
        Assert.Contains("Title *:", text, StringComparison.Ordinal);
        Assert.Contains("Assign to:", text, StringComparison.Ordinal);
        Assert.Contains("fe-dev", text, StringComparison.Ordinal);
        Assert.Contains("OK", text, StringComparison.Ordinal);
        Assert.Contains("Cancel", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_blank_required_field_keeps_the_form_open_and_names_the_field()
    {
        using var form = new FormDialog("Add a task", Fields);
        h.Begin(form);

        Assert.False(form.Submit());

        Assert.Null(form.Values);
        Assert.Equal("Title is required.", form.Problem);
        Assert.Contains("Title is required.", h.Render(), StringComparison.Ordinal);
    }

    [Fact]
    public void Whitespace_only_counts_as_blank_and_values_are_trimmed()
    {
        using var form = new FormDialog("Add a task", Fields);
        h.Begin(form);
        form.SetValue("title", "   ");
        Assert.False(form.Submit());

        form.SetValue("title", "  Login form ");
        Assert.True(form.Submit());

        Assert.Equal("Login form", form.Values!["title"]);
        Assert.Equal("fe-dev", form.Values["assignee"]);
    }

    [Fact]
    public void The_palette_reports_a_parse_error_and_keeps_a_history_navigated_with_the_arrows()
    {
        model.SetProjects([new KnownProject("p1", "shop", "/w/shop", "http://s", T0)]);
        using var palette = new PaletteDialog(h.App, model, "p1", "shop", (_, _, _, _) => Task.FromResult(new PaletteResult(0, "")));
        h.Begin(palette);

        palette.Line = "send a \"one";
        palette.Submit();
        palette.Line = "send a \"two";
        palette.Submit();

        Assert.Equal(["send a \"one", "send a \"two"], model.PaletteHistory.Items);
        Assert.Contains(model.PaletteOutput.Lines, l => l.StartsWith("Unbalanced quote", StringComparison.Ordinal));
        var screen = h.Render();
        Assert.Contains("> send a \"two", screen, StringComparison.Ordinal);
        Assert.Contains("palette · shop", screen, StringComparison.Ordinal);
        Assert.Equal("", palette.Line);
    }

    [Theory]
    [InlineData('y', true)]
    [InlineData('n', false)]
    public void A_palette_confirmation_ignores_y_and_n_for_half_a_second(char key, bool yes)
    {
        var time = new FakeTimeProvider(T0);
        Task<bool>? answer = null;
        using var palette = AskingPalette(time, a => answer = a);

        h.Press(new Key(key)); // typed before the question was read
        Assert.False(answer!.IsCompleted);
        Assert.Contains("Stop fe-dev now?", palette.Question, StringComparison.Ordinal);
        time.Advance(ConsoleScreen.ConfirmationPause - TimeSpan.FromMilliseconds(1));
        h.Press(new Key(key));
        Assert.False(answer.IsCompleted);
        time.Advance(TimeSpan.FromMilliseconds(1));
        h.Press(new Key(key));

        Assert.Equal(yes, Answer(answer));
        Assert.Null(palette.Question);
        Assert.Equal("", palette.Line); // the ignored keys are not typed either
    }

    [Fact]
    public void Esc_cancels_a_palette_confirmation_at_once()
    {
        Task<bool>? answer = null;
        using var palette = AskingPalette(new FakeTimeProvider(T0), a => answer = a);

        h.Press(Key.Esc);

        Assert.False(Answer(answer!));
        Assert.Null(palette.Question);
    }

    /// <summary>A palette whose command has just asked "Stop fe-dev now?".</summary>
    PaletteDialog AskingPalette(TimeProvider time, Action<Task<bool>> asked)
    {
        var palette = new PaletteDialog(h.App, model, "p1", "shop", (_, _, confirm, _) =>
        {
            asked(confirm("Stop fe-dev now?"));
            return new TaskCompletionSource<PaletteResult>().Task;
        }, time);
        h.Begin(palette);
        palette.Line = "stop --now fe-dev";
        palette.Submit();
        h.App.TimedEvents!.RunTimers();
        Assert.Contains("Stop fe-dev now?", h.Render(), StringComparison.Ordinal);
        return palette;
    }

    static bool? Answer(Task<bool> task) => task.IsCompletedSuccessfully ? task.Result : null;

    [Fact]
    public void An_empty_line_in_the_palette_explains_what_to_type()
    {
        using var palette = new PaletteDialog(h.App, model, "p1", "shop", (_, _, _, _) => Task.FromResult(new PaletteResult(0, "")));
        h.Begin(palette);

        palette.Submit();

        Assert.Contains(model.PaletteOutput.Lines, l => l.StartsWith("Type a team command", StringComparison.Ordinal));
        Assert.Empty(model.PaletteHistory.Items);
    }

    [Fact]
    public void The_help_lists_every_key_of_the_console_ui_contract_and_toggles_with_a_question_mark()
    {
        model.SetProjects([new KnownProject("p1", "shop", "/w/shop", "http://s", T0)]);
        model.View = ConsoleView.Overview;
        var actions = new ScreenActions { Navigate = v => model.View = v };
        using var screen = ConsoleScreen.For(h.App, model, new FakeTimeProvider(T0), actions);
        h.Begin(screen);

        Assert.True(screen.HandleKey(new Key('?')));
        var help = h.Render();

        foreach (var key in new[] { "y / n", "  v ", "1-9", "Tab", "Enter", "l / r", "  a ", "  s ", "x / X", "  R ", "m / d", "  t / f ", "  A ", "  P ", "  F ", "  : ", "o / p", "Esc", "  ? ", "  q " })
        {
            Assert.Contains(key, HelpView.Text, StringComparison.Ordinal);
        }
        Assert.All(HelpView.Text.Split('\n'), l => Assert.True(l.Length <= 78, l)); // whole at 80×24
        Assert.True(HelpView.Text.Split('\n').Length <= 20);
        Assert.Contains("command palette", help, StringComparison.Ordinal);
        Assert.True(screen.HandleKey(new Key('?')));
        Assert.DoesNotContain("command palette", h.Render(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_text_dialog_wraps_and_scrolls_to_the_end_and_escapes_what_it_shows()
    {
        var text = "snake_case start\n" + new string('w', 300) + "\n" + string.Join('\n', Enumerable.Range(1, 60).Select(i => $"line {i}"))
            + "\n" + (char)0x1b + "[31mTHE-END";
        using var dialog = new TextDialog("architect → be-dev", text);
        h.Begin(dialog);

        var top = h.Render();
        Assert.Contains("architect → be-dev", top, StringComparison.Ordinal);
        Assert.Contains("snake_case start", top, StringComparison.Ordinal);
        Assert.Equal(300, top.Count(c => c == 'w'));
        Assert.DoesNotContain("THE-END", top, StringComparison.Ordinal);
        for (var i = 0; i < 10; i++)
        {
            h.Press(Key.PageDown);
        }

        var end = h.Render();
        Assert.Contains("\\u001b[31mTHE-END", end, StringComparison.Ordinal);
        Assert.DoesNotContain((char)0x1b, end);
        h.Press(Key.Home);
        Assert.Contains("snake_case start", h.Render(), StringComparison.Ordinal);
    }

    /// <summary>T-41: `yy` must not approve what nobody read, nor a y before the end of the request was on screen.</summary>
    [Fact]
    public void The_request_dialog_takes_y_only_after_a_moment_and_once_the_end_was_shown()
    {
        var time = new FakeTimeProvider(T0);
        using var dialog = new RequestDialog("be-dev: permission request", new string('x', 6000) + " && rm -rf THE-END", time);
        h.Begin(dialog);
        Assert.DoesNotContain("THE-END", h.Render(), StringComparison.Ordinal);

        h.Press(Key.Y); // the second half of a double press
        Assert.Null(dialog.Answer);
        time.Advance(RequestDialog.Pause);
        h.Press(Key.Y);
        Assert.Null(dialog.Answer);
        h.Press(Key.End);
        Assert.Contains("THE-END", h.Render(), StringComparison.Ordinal);
        h.Press(Key.Y);

        Assert.True(dialog.Answer);
    }

    [Fact]
    public void The_request_dialog_takes_n_at_any_point_and_esc_answers_nothing()
    {
        var time = new FakeTimeProvider(T0);
        using (var no = new RequestDialog("request", new string('x', 6000), time))
        {
            h.Begin(no);
            h.Render();
            time.Advance(RequestDialog.Pause);
            h.Press(Key.N);
            Assert.False(no.Answer);
        }
        using var closed = new RequestDialog("request", "short", time);
        h.Begin(closed);
        Assert.Contains("[y] yes  [n] no", h.Render(), StringComparison.Ordinal);
        h.Press(Key.Esc);
        Assert.Null(closed.Answer);
    }

    [Fact]
    public void Shortcuts_are_inactive_while_a_text_field_has_focus()
    {
        model.SetProjects([new KnownProject("p1", "shop", "/w/shop", "http://s", T0)]);
        var ran = new List<string>();
        var actions = new ScreenActions
        {
            Navigate = v => model.View = v,
            Run = (_, args, _, _) =>
            {
                ran.Add(string.Join(' ', args));
                return Task.FromResult(new PaletteResult(0, ""));
            },
        };
        model.View = new ConsoleView.Project("p1", ProjectPane.Agents);
        using var screen = ConsoleScreen.For(h.App, model, new FakeTimeProvider(T0), actions);
        var field = new Terminal.Gui.Views.TextField { X = 0, Y = 5, Width = 20 };
        screen.Add(field);
        h.Begin(screen);
        field.SetFocus();

        Assert.False(screen.HandleKey(new Key('o')));
        Assert.False(screen.HandleKey(new Key('t')));
        Assert.Equal(new ConsoleView.Project("p1", ProjectPane.Agents), model.View);
        Assert.Empty(ran);
    }
}
