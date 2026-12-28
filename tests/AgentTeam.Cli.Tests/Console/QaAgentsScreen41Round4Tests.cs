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

/// <summary>QA probes for T-41 round 4: pauses and commands across every screen, the overview's rows, long input.</summary>
public sealed class QaAgentsScreen41Round4Tests : IDisposable
{
    static readonly DateTimeOffset T0 = new(2026, 12, 28, 8, 0, 0, TimeSpan.Zero);
    static readonly ConsoleView Project = new ConsoleView.Project("p1", ProjectPane.Agents);

    readonly FakeTimeProvider time = new(T0);
    readonly ConsoleModel model = new();
    readonly TempDirs dirs = new();
    readonly ScriptedDialogs dialogs = new();
    readonly List<(string QuestionId, bool Yes)> answered = [];
    readonly List<(Func<string, Task<bool>> Confirm, TaskCompletionSource<PaletteResult> Done)> runs = [];
    ConsoleHarness? h;

    public QaAgentsScreen41Round4Tests()
    {
        model.SetProjects([new KnownProject("p1", "shop", "/w/shop", "http://s", T0), new KnownProject("p2", "blog", "/w/blog", "http://s", T0)]);
        foreach (var id in new[] { "p1", "p2" })
        {
            model.UpdateSnapshot(id, s => s with
            {
                State = ProjectState.Online,
                Runners = [new RunnerView(id, "be-dev", new RunnerStatusView(null, DisplayState.Running, null))],
            });
        }
        model.View = Project;
    }

    public void Dispose()
    {
        h?.Dispose();
        dirs.Dispose();
    }

    static PendingQuestion Ask(string id, string? request = "Bash: rm -r x", int minutesAgo = 1, string project = "p1") =>
        new(project, "be-dev", id, "Bash", request, T0.AddMinutes(-minutesAgo), T0.AddMinutes(15 - minutesAgo));

    static ConsoleView View(string name) => name switch
    {
        "overview" => ConsoleView.Overview,
        "agent" => new ConsoleView.Agent("p1", "be-dev", false),
        "feed" => new ConsoleView.Feed("p1"),
        _ => Project,
    };

    /// <summary>The screen for a view, in the same application, as the host builds it after a navigation.</summary>
    ConsoleScreen Open(ConsoleView view, int width = 140, int height = 40)
    {
        model.View = view;
        h ??= ConsoleHarness.Create(width, height);
        var screen = ConsoleScreen.For(h.App, model, time, new ScreenActions
        {
            Navigate = v => model.View = v,
            Dialogs = dialogs,
            Run = (_, _, confirm, _) =>
            {
                var done = new TaskCompletionSource<PaletteResult>();
                runs.Add((confirm, done));
                return done.Task;
            },
            Answer = (q, yes) =>
            {
                answered.Add((q.QuestionId, yes));
                return Task.FromResult(new ActionResult(true, "Answered."));
            },
        });
        h.Begin(screen);
        return screen;
    }

    void Wait(double seconds) => time.Advance(TimeSpan.FromSeconds(seconds));

    async Task<string> PumpUntil(Func<string, bool> ok)
    {
        for (var i = 0; ; i++)
        {
            h!.App.TimedEvents!.RunTimers();
            var text = h.Render();
            if (ok(text) || i == 200) return text;
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    // ---- a command, then another screen, then y ----------------------------------------------------------------------

    public static TheoryData<string, char, string> Moves()
    {
        var data = new TheoryData<string, char, string>();
        foreach (var (from, keys) in new[] { ("project", "sxXRmd"), ("agent", "sxXRmd"), ("feed", "md") })
        {
            foreach (var key in keys)
            {
                data.Add(from, key, "overview");
                data.Add(from, key, "project");
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Moves))]
    public async Task A_command_started_anywhere_holds_y_on_the_next_screen_until_it_asked_and_was_answered(string from, char key, string to)
    {
        dialogs.Answers.Enqueue(new Dictionary<string, string> { ["to"] = "be-dev", ["body"] = "hi" });
        model.SetQuestions([Ask("q1")]);
        using var first = Open(View(from));
        Wait(5);
        first.HandleKey(new Key(key));
        var run = Assert.Single(runs);
        using var second = Open(View(to));
        Wait(5);
        second.Refresh();

        second.HandleKey(Key.Y);
        second.HandleKey(Key.N);
        Assert.Empty(answered);

        var answer = run.Confirm("Really now?");
        Assert.Contains("Really now?", await PumpUntil(s => s.Contains("Really now?", StringComparison.Ordinal)), StringComparison.Ordinal);
        second.HandleKey(Key.Y);
        Assert.False(answer.IsCompleted);
        Wait(1);
        second.HandleKey(Key.Y);
        Assert.True(await answer.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.Empty(answered);

        run.Done.SetResult(new PaletteResult(0, "All stopped."));
        Assert.Contains("All stopped.", await PumpUntil(s => s.Contains("All stopped.", StringComparison.Ordinal)), StringComparison.Ordinal);
        Wait(2);
        second.HandleKey(Key.Y);
        Assert.Equal([("q1", true)], answered); // nothing is locked for ever
    }

    [Fact]
    public async Task Two_commands_from_two_screens_each_hold_y_and_a_failed_one_frees_it()
    {
        model.SetQuestions([Ask("q1")]);
        using var project = Open(Project);
        project.HandleKey(new Key('X'));
        using var agent = Open(View("agent"));
        agent.HandleKey(new Key('R'));
        using var overview = Open(ConsoleView.Overview);
        Wait(5);
        runs[0].Done.SetException(new InvalidOperationException("no runner"));
        await PumpUntil(s => s.Contains("no runner", StringComparison.Ordinal));
        overview.HandleKey(Key.Y);
        Assert.Empty(answered);
        runs[1].Done.SetResult(new PaletteResult(0, "restarted"));
        await PumpUntil(s => s.Contains("restarted", StringComparison.Ordinal));

        overview.HandleKey(Key.Y);

        Assert.Equal([("q1", true)], answered);
    }

    // ---- a pause cut short -------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("project", "feed")]
    [InlineData("project", "agent")]
    [InlineData("overview", "feed")]
    public void A_question_seen_for_a_tenth_of_a_second_before_another_screen_is_not_approved_on_the_way_back(string at, string away)
    {
        using var screen = Open(View(at));
        Wait(5);
        model.SetQuestions([Ask("q1")]);
        screen.Refresh();
        Wait(0.1);
        using var other = Open(View(away)); // the key was meant for the screen before the question came
        for (var i = 0; i < 10; i++)
        {
            Wait(1);
            other.Refresh();
        }
        using var back = Open(View(at));

        back.HandleKey(Key.Y);

        Assert.Empty(answered);
    }

    [Theory]
    [InlineData("project")]
    [InlineData("overview")]
    public void A_pause_does_not_run_out_under_a_dialog(string at)
    {
        using var screen = Open(View(at));
        Wait(5);
        model.SetQuestions([Ask("q1")]);
        screen.Refresh();
        Wait(0.1);
        dialogs.WhileOpen = () =>
        {
            using var dialog = new TextDialog("a text", "words");
            var session = h!.Begin(dialog);
            Wait(0.5);
            screen.Refresh(); // the poll, every 500 ms
            Wait(0.6);
            h.App.End(session);
        };
        screen.HandleKey(new Key('v'));

        screen.HandleKey(Key.Y);

        Assert.Empty(answered);
    }

    [Fact]
    public void A_question_seen_for_a_tenth_of_a_second_before_an_attach_is_not_approved_on_the_way_back()
    {
        using var screen = Open(Project);
        Wait(5);
        model.SetQuestions([Ask("q1")]);
        screen.Refresh();
        Wait(0.1);
        model.Prompts.Close(); // the application ends for the attach
        Wait(60);
        using var back = Open(Project);

        back.HandleKey(Key.Y);

        Assert.Empty(answered);
    }

    [Theory]
    [InlineData("project")]
    [InlineData("overview")]
    public void Going_to_and_fro_does_not_shorten_the_pause_nor_lock_the_answer(string at)
    {
        using var first = Open(View(at));
        model.SetQuestions([Ask("q1")]);
        first.Refresh();
        for (var i = 0; i < 6; i++)
        {
            Wait(0.1);
            using var next = Open(View(i % 2 == 0 ? "overview" : "project"));
            next.HandleKey(Key.Y);
            next.HandleKey(Key.N);
        }
        Assert.Empty(answered);
        using var last = Open(View(at));
        Wait(1);
        last.HandleKey(Key.N);
        Assert.Equal([("q1", false)], answered);
    }

    [Fact]
    public void Another_projects_question_is_not_approved_as_its_screen_opens()
    {
        model.SetQuestions([Ask("q1"), Ask("q2", project: "p2")]);
        using var shop = Open(Project);
        Wait(5);
        shop.HandleKey(Key.Y);
        shop.HandleKey(new Key('p'));
        Assert.Equal(new ConsoleView.Project("p2", ProjectPane.Agents), model.View);
        using var blog = Open(model.View);

        blog.HandleKey(Key.Y);

        Assert.Equal([("q1", true)], answered);
    }

    [Theory]
    [InlineData("project")]
    [InlineData("overview")]
    public void The_request_that_loads_under_the_help_or_a_small_terminal_waits(string at)
    {
        model.SetQuestions([Ask("q1", null)]);
        using var screen = Open(View(at));
        Wait(5);
        screen.HandleKey(new Key('?'));
        model.SetRequest("q1", "Bash: rm -r x");
        screen.Refresh();
        Wait(5);
        screen.HandleKey(Key.Y);
        screen.HandleKey(new Key('?'));
        screen.HandleKey(Key.Y);
        Assert.Empty(answered);
        h!.App.Driver!.SetScreenSize(39, 9);
        screen.Refresh();
        Wait(5);
        screen.HandleKey(Key.Y);
        h.App.Driver!.SetScreenSize(140, 40);
        screen.HandleKey(Key.Y);
        Assert.Empty(answered);
        Wait(1);
        screen.HandleKey(Key.Y);
        Assert.Equal([("q1", true)], answered);
    }

    [Fact]
    public void An_arrow_at_the_end_of_the_list_does_not_end_the_pause()
    {
        model.SetQuestions([Ask("q1", minutesAgo: 4), Ask("q2")]);
        using var screen = Open(ConsoleView.Overview);
        Wait(5);
        model.SetQuestions([Ask("q2")]);
        screen.Refresh();
        screen.HandleKey(Key.CursorDown);

        screen.HandleKey(Key.Y);

        Assert.Empty(answered);
    }

    // ---- the overview's rows -----------------------------------------------------------------------------------------

    [Theory]
    [InlineData(80, 24)]
    [InlineData(80, 15)]
    [InlineData(80, 10)]
    [InlineData(40, 10)]
    public void A_yes_on_the_overview_always_has_its_whole_row_on_screen(int width, int height)
    {
        model.View = ConsoleView.Overview;
        model.SetQuestions([.. Enumerable.Range(1, 30).Select(i => Ask($"q{i}", $"rm {i:00}Z", 14))]);
        using var screen = Open(ConsoleView.Overview, width, height);
        var direct = 0;
        for (var i = 1; i <= 30; i++)
        {
            var visible = h!.Render().Split('\n').Any(l => l.Contains("> ", StringComparison.Ordinal) && l.Contains($"rm {i:00}Z", StringComparison.Ordinal));
            answered.Clear();
            screen.HandleKey(Key.Y);
            Assert.True(visible || answered.Count == 0, $"question {i} approved, not on screen:\n{h.Render()}");
            direct += answered.Count;
            Wait(6); // the result in the status line goes
            screen.Refresh();
            screen.HandleKey(Key.CursorDown);
        }
        Assert.Equal(width < 80 ? 0 : 30, direct); // at 40 columns every row is cut: y opens it
    }

    [Fact]
    public void The_selected_row_stays_on_screen_after_a_resize()
    {
        model.SetQuestions([.. Enumerable.Range(1, 15).Select(i => Ask($"q{i}", $"rm {i:00}Z", 14))]);
        using var screen = Open(ConsoleView.Overview, 80, 40);
        for (var i = 0; i < 14; i++) screen.HandleKey(Key.CursorDown);
        h!.App.Driver!.SetScreenSize(80, 12);
        screen.Refresh(); // the poll, every 500 ms
        var visible = h.Render().Contains("rm 15Z", StringComparison.Ordinal);

        screen.HandleKey(Key.Y);

        Assert.True(visible || answered.Count == 0, h.Render());
    }

    // ---- long input --------------------------------------------------------------------------------------------------

    AgentLog Log(string command, string output)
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
            ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_result", ["content"] = output, ["is_error"] = false }) },
        }.ToJsonString(), stderr: false);
        var log = new AgentLog(files);
        log.Poll();
        return log;
    }

    [Theory]
    [InlineData("a=b ")]
    [InlineData("-a b ")]
    [InlineData("-a ")]
    [InlineData(" ")]
    [InlineData("a/")]
    [InlineData("a-a.")]
    [InlineData("'")]
    [InlineData("\"")]
    [InlineData("\\")]
    [InlineData("\\\"")]
    [InlineData("python -m ")]
    [InlineData("\n   ")]
    [InlineData("(")]
    [InlineData("dotnet ")]
    [InlineData("test.")]
    [InlineData("1 passed ")]
    [InlineData("Passed: 1, ")]
    public void Two_hundred_kilobytes_of_a_command_or_of_output_do_not_hold_the_console(string part)
    {
        var many = string.Concat(Enumerable.Repeat(part, 200_000 / part.Length));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Log("dotnet " + many, "ok");
        var command = clock.Elapsed;
        clock.Restart();
        Log("dotnet test", many);

        Assert.True(command < TimeSpan.FromSeconds(5), $"command: {command}");
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"output: {clock.Elapsed}");
    }

    [Theory]
    [InlineData("cd a &&\n  dotnet test", true)]
    [InlineData("cd a && \\\n  dotnet test", true)]
    [InlineData("(cd a; pytest -q)", true)]
    [InlineData("FOO=\"a b\" dotnet test", true)]
    [InlineData("timeout 60 dotnet test", true)]
    [InlineData("npm --prefix web run test", true)]
    [InlineData("dotnet build -c Release && dotnet test --no-build", true)]
    [InlineData("python -m pytest", true)]
    [InlineData("dotnet build; ls test", false)]
    [InlineData("echo 'a\ndotnet test\n'", false)]
    [InlineData("git log --grep pytest", false)]
    public void The_faster_search_still_knows_a_test_command(string command, bool tests) =>
        Assert.Equal(tests, Log(command, "==== 5 passed in 0.12s ====").Activities[^1].Kind == ActivityKind.Tests);
}
