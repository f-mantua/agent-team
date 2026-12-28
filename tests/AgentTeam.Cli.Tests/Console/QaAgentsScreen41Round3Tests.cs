using System.Text.Json.Nodes;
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

/// <summary>QA probes for T-41 round 3: y/n on the overview and across screens, cut requests, test commands, full text.</summary>
public sealed class QaAgentsScreen41Round3Tests : IDisposable
{
    static readonly DateTimeOffset T0 = new(2026, 12, 28, 6, 0, 0, TimeSpan.Zero);

    readonly FakeTimeProvider time = new(T0);
    readonly ConsoleModel model = new();
    readonly TempDirs dirs = new();
    readonly ScriptedDialogs dialogs = new();
    readonly List<(string QuestionId, bool Yes)> answered = [];
    readonly TaskCompletionSource<PaletteResult> running = new();
    ConsoleHarness? h;

    public QaAgentsScreen41Round3Tests()
    {
        model.SetProjects([new KnownProject("p1", "shop", "/w/shop", "http://s", T0)]);
        model.UpdateSnapshot("p1", s => s with
        {
            State = ProjectState.Online,
            Runners = [.. new[] { "fe-dev", "be-dev" }.Select(n => new RunnerView("p1", n, new RunnerStatusView(new RunnerState
            {
                Agent = n, ProjectId = "p1", Cli = "claude", Pid = 1, State = RunnerStatus.Running, Since = T0.AddMinutes(-3), SessionId = "s",
            }, DisplayState.Running, null)))],
        });
        model.View = new ConsoleView.Project("p1", ProjectPane.Agents);
    }

    public void Dispose()
    {
        h?.Dispose();
        dirs.Dispose();
    }

    static PendingQuestion Ask(string id, string agent, string? request, int minutesAgo = 1) =>
        new("p1", agent, id, "Bash", request, T0.AddMinutes(-minutesAgo), T0.AddMinutes(15 - minutesAgo));

    ConsoleScreen Show(int width = 140, int height = 40)
    {
        h?.Dispose();
        h = ConsoleHarness.Create(width, height);
        return Open();
    }

    /// <summary>The screen for the model's view, as the host builds it after a navigation, in the same application.</summary>
    ConsoleScreen Open()
    {
        var screen = ConsoleScreen.For(h!.App, model, time, new ScreenActions
        {
            Navigate = v => model.View = v,
            Dialogs = dialogs,
            Run = (_, _, _, _) => running.Task,
            Answer = (q, yes) =>
            {
                answered.Add((q.QuestionId, yes));
                return Task.FromResult(new ActionResult(true, "Answered."));
            },
        });
        h.Begin(screen);
        return screen;
    }

    // ---- the overview -------------------------------------------------------------------------------------------

    [Fact]
    public void A_double_y_on_the_overview_does_not_approve_the_next_question()
    {
        model.View = ConsoleView.Overview;
        model.SetQuestions([Ask("q1", "be-dev", "Bash: ls", 4), Ask("q2", "fe-dev", "Bash: rm -r x", 1)]);
        using var screen = Show();
        time.Advance(TimeSpan.FromSeconds(5));
        screen.HandleKey(Key.Y);
        Assert.Equal([("q1", true)], answered);
        time.Advance(TimeSpan.FromMilliseconds(100));
        model.SetQuestions([Ask("q2", "fe-dev", "Bash: rm -r x", 1)]); // the poll: q2 slides under the selection
        screen.Refresh();

        screen.HandleKey(Key.Y);

        Assert.Equal([("q1", true)], answered);
    }

    [Fact]
    public void A_request_that_has_just_arrived_on_the_overview_is_not_approved_by_a_key_already_typed()
    {
        model.View = ConsoleView.Overview;
        model.SetQuestions([Ask("q1", "be-dev", null)]);
        using var screen = Show();
        time.Advance(TimeSpan.FromSeconds(5));
        model.SetRequest("q1", "Bash: rm -r x");
        screen.Refresh();

        screen.HandleKey(Key.Y);

        Assert.Empty(answered);
    }

    [Fact]
    public void A_question_below_the_end_of_the_overview_is_not_approved_unseen()
    {
        model.View = ConsoleView.Overview;
        model.SetQuestions([.. Enumerable.Range(1, 30).Select(i => Ask($"q{i}", "be-dev", $"Bash: command-{i:00}", 14))]);
        using var screen = Show(80, 24);
        for (var i = 0; i < 29; i++) screen.HandleKey(Key.CursorDown);
        time.Advance(TimeSpan.FromSeconds(5));
        var visible = h!.Render().Contains("command-30", StringComparison.Ordinal);

        screen.HandleKey(Key.Y);

        Assert.True(visible || answered.Count == 0, "the selected request is not on screen, y approved it");
    }

    // ---- across screens -----------------------------------------------------------------------------------------

    [Fact]
    public void Y_after_X_and_a_change_of_screen_does_not_approve_a_permission_question()
    {
        model.SetQuestions([Ask("q1", "be-dev", "Bash: rm -r x")]);
        using var project = Show();
        time.Advance(TimeSpan.FromSeconds(5));
        project.HandleKey(new Key('X')); // its "stop now?" is still to come
        project.HandleKey(new Key('o'));
        using var overview = Open();

        overview.HandleKey(Key.Y);

        Assert.Empty(answered);
    }

    // ---- cut requests -------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Whatever_the_size_a_direct_yes_means_that_the_whole_request_was_on_screen(bool overview)
    {
        var wrong = new List<string>();
        foreach (var (width, height) in new[] { (40, 10), (60, 15), (80, 15), (80, 24), (99, 24), (100, 30), (140, 40) })
        {
            foreach (var filler in new[] { "word ", "x", "漢", "a  b " })
            {
                for (var length = 1; length <= 150; length += 3)
                {
                    var body = string.Concat(Enumerable.Repeat(filler, length));
                    var request = ConsoleText.SafeOneLine(AgentTeam.Contracts.PermissionQuestion.Body("be-dev", "claude", $"tool \"Bash\", input command=\"{body}ZEND\", in \"/w\""));
                    model.View = overview ? ConsoleView.Overview : new ConsoleView.Project("p1", ProjectPane.Agents);
                    model.SetQuestions([Ask("q1", "be-dev", request)]);
                    answered.Clear();
                    using var screen = Show(width, height);
                    var shown = h!.Render();
                    screen.HandleKey(Key.Y);
                    // Wrapping may break the marker over two rows: its last letters and the closing quote are enough.
                    var whole = string.Concat(shown.Where(c => !char.IsWhiteSpace(c) && c != '│')).Contains("ZEND", StringComparison.Ordinal)
                        || (!overview && !shown.Contains('…', StringComparison.Ordinal));
                    if (answered.Count > 0 && !whole) wrong.Add($"{width}x{height} '{filler}'*{length}");
                }
            }
        }
        Assert.True(wrong.Count == 0, string.Join('\n', wrong.Take(20)));
    }

    [Theory]
    [InlineData(80, 24)]
    [InlineData(80, 15)]
    [InlineData(80, 10)]
    [InlineData(40, 10)]
    public void The_real_dialog_can_be_read_to_its_end_and_approved_at_every_size(int width, int height)
    {
        using var harness = ConsoleHarness.Create(width, height);
        using var dialog = new RequestDialog("be-dev: permission request",
            "Bash: git status && " + string.Concat(Enumerable.Repeat("echo long && ", 200)) + "rm -rf /THE-END", time);
        harness.Begin(dialog);
        Assert.DoesNotContain("THE-END", harness.Render(), StringComparison.Ordinal);
        time.Advance(RequestDialog.Pause);
        harness.Press(Key.Y);
        Assert.Null(dialog.Answer);
        for (var i = 0; i < 400 && dialog.Answer is null; i++)
        {
            harness.Press(Key.PageDown);
            if (harness.Render().Contains("THE-END", StringComparison.Ordinal)) break;
            harness.Press(Key.Y);
            Assert.Null(dialog.Answer);
        }
        Assert.Contains("[y] yes", harness.Render(), StringComparison.Ordinal);
        harness.Press(Key.Y);
        Assert.True(dialog.Answer);
    }

    // ---- activity -----------------------------------------------------------------------------------------------

    AgentLog Log(string command, string output, bool error)
    {
        var files = RunnerFiles.For(dirs.DataDir, "p1", "be-dev", time);
        files.EnsureDirectory();
        files.WriteAgent(new RunnerAgent("p1", "http://s", new AgentSpec { Name = "be-dev", Role = "dev", Cli = "claude", Workdir = "/w" }));
        files.LogCli(1, new JsonObject
        {
            ["type"] = "assistant",
            ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_use", ["name"] = "Bash", ["input"] = new JsonObject { ["command"] = command } }) },
        }.ToJsonString(), stderr: false);
        files.LogCli(1, new JsonObject
        {
            ["type"] = "user",
            ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_result", ["content"] = output, ["is_error"] = error }) },
        }.ToJsonString(), stderr: false);
        var log = new AgentLog(files);
        log.Poll();
        return log;
    }

    [Theory]
    [InlineData("dotnet test --project tests/A", true)]
    [InlineData("cd web && CI=1 npx vitest run", true)]
    [InlineData("npm run test:unit", true)]
    [InlineData("./scripts/check.sh --browser", true)]
    [InlineData("python3 -m pytest -q", true)]
    [InlineData("dotnet build\ndotnet test", true)]
    [InlineData("git commit -m \"run dotnet test && pytest\"", false)]
    [InlineData("cat tests/pytest.ini", false)]
    [InlineData("grep -rn pytest .", false)]
    [InlineData("ls test", false)]
    public void Only_a_test_runner_that_runs_gives_test_results(string command, bool tests)
    {
        var last = Log(command, "==== 5 passed in 0.12s ====", error: false).Activities[^1];

        Assert.Equal(tests, last.Kind == ActivityKind.Tests);
    }

    [Fact]
    public void A_long_command_opens_whole_with_its_line_breaks()
    {
        var command = "echo start\n" + new string('x', 400) + "\necho THE-END";

        var line = Log(command, "ok", error: false).Activities.First(a => a.Kind == ActivityKind.Command);

        Assert.DoesNotContain('\n', line.Text);
        Assert.Contains(command, line.Full(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("a=b ")]
    [InlineData("-a b ")]
    [InlineData("timeout -a ")]
    [InlineData("a/")]
    [InlineData("'")]
    [InlineData("\\\"")]
    [InlineData("python -m ")]
    public void A_huge_odd_command_does_not_hold_the_console(string part)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();

        Log("dotnet " + string.Concat(Enumerable.Repeat(part, 20_000)), "5 passed", error: false);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"{part}: {clock.Elapsed}");
    }
}
