using System.Text.Json.Nodes;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Cli.Console.Views;
using AgentTeam.Contracts;
using AgentTeam.Runner;
using Microsoft.Extensions.Time.Testing;
using Terminal.Gui.Input;

namespace AgentTeam.Cli.Tests.Console;

/// <summary>QA acceptance probes for the console's project screen (T-41): keys, y/n safety, sizes, test results.</summary>
public sealed class QaAgentsScreen41Tests : IDisposable
{
    static readonly DateTimeOffset T0 = new(2026, 12, 27, 20, 14, 0, TimeSpan.Zero);

    readonly FakeTimeProvider time = new(T0);
    readonly ConsoleModel model = new();
    readonly TempDirs dirs = new();
    readonly ScriptedDialogs dialogs = new();
    readonly List<string> did = [];
    readonly List<(string QuestionId, bool Yes)> answered = [];
    Func<Func<string, Task<bool>>, Task<PaletteResult>> run = _ => Task.FromResult(new PaletteResult(0, "done"));
    ConsoleHarness? h;

    public QaAgentsScreen41Tests()
    {
        model.SetProjects([new KnownProject("p1", "shop", "/w/shop", "http://s", T0), new KnownProject("p2", "api", "/w/api", "http://s", T0)]);
        Runners("fe-dev", "be-dev", "tester");
        model.View = new ConsoleView.Project("p1", ProjectPane.Agents);
    }

    public void Dispose()
    {
        h?.Dispose();
        dirs.Dispose();
    }

    void Runners(params string[] names) => model.UpdateSnapshot("p1", s => s with
    {
        State = ProjectState.Online,
        Runners = [.. names.Select(n => new RunnerView("p1", n, new RunnerStatusView(new RunnerState
        {
            Agent = n, ProjectId = "p1", Cli = "claude", Pid = 1, State = RunnerStatus.Running, Since = T0.AddMinutes(-3), SessionId = "s",
        }, DisplayState.Running, null)))],
    });

    static PendingQuestion Ask(string id, string agent, string? request, int minutesAgo = 1) =>
        new("p1", agent, id, "Bash", request, T0.AddMinutes(-minutesAgo), T0.AddMinutes(15 - minutesAgo));

    ConsoleScreen Show(int width = 140, int height = 40)
    {
        h?.Dispose();
        h = ConsoleHarness.Create(width, height);
        var screen = ConsoleScreen.For(h.App, model, time, new ScreenActions
        {
            Navigate = v => did.Add(v.ToString()),
            Attach = (_, agent) => did.Add("attach " + agent),
            Dialogs = dialogs,
            Run = (_, args, confirm, _) =>
            {
                did.Add(string.Join(' ', args));
                return run(confirm);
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

    string[] Rows() => h!.Render().Split('\n');

    // ---- 1. keys and sizes --------------------------------------------------------------------------------------

    [Theory]
    [InlineData(80, 24)]
    [InlineData(140, 40)]
    [InlineData(80, 12)]
    public void Every_project_key_does_its_own_thing_at_every_size(int width, int height)
    {
        using var screen = Show(width, height);
        string? Selected() => model.Selection.Get(ConsoleModel.AgentList("p1"));
        string Press(Key key)
        {
            did.Clear();
            Assert.True(screen.HandleKey(key), key.ToString());
            return string.Join("; ", did);
        }

        Press(new Key('2'));
        Assert.Equal("be-dev", Selected());
        Press(Key.Tab);
        Assert.Equal("tester", Selected());
        Press(Key.Tab.WithShift);
        Press(Key.CursorUp);
        Assert.Equal("fe-dev", Selected());
        Press(Key.CursorUp);
        Assert.Equal("fe-dev", Selected()); // arrows do not wrap
        Assert.Equal("attach fe-dev", Press(new Key('a')));
        Assert.Contains("AgentName = fe-dev", Press(Key.Enter), StringComparison.Ordinal);
        Assert.Contains("AgentName = fe-dev", Press(new Key('l')), StringComparison.Ordinal);
        Assert.StartsWith("Feed", Press(new Key('f')), StringComparison.Ordinal);
        Assert.StartsWith("Overview", Press(new Key('o')), StringComparison.Ordinal);
        Assert.Contains("ProjectId = p2", Press(new Key('p')), StringComparison.Ordinal);
        Assert.StartsWith("Overview", Press(Key.Esc), StringComparison.Ordinal);
        Assert.Equal("up fe-dev", Press(new Key('s')));
        Assert.Equal("stop fe-dev", Press(new Key('x')));
        Assert.Equal("stop --now fe-dev", Press(new Key('X')));
        Assert.Equal("restart fe-dev", Press(new Key('R')));
        foreach (var key in "mdt") Assert.Equal("", Press(new Key(key)));
        Assert.Equal(["Send a message", "Send a directive", "Add a task"], dialogs.Asked.Select(a => a.Title));
        screen.HandleKey(new Key('F')); // forgets projects on the overview only
        Assert.DoesNotContain("orget", string.Join('\n', Rows()), StringComparison.Ordinal);
        Assert.Empty(answered);
    }

    [Theory]
    [InlineData(80, 10)]
    [InlineData(80, 15)]
    [InlineData(140, 18)]
    [InlineData(60, 12)]
    [InlineData(40, 10)]
    public void A_low_terminal_keeps_one_request_line_the_keys_and_the_selected_agent(int width, int height)
    {
        Runners([.. Enumerable.Range(1, 12).Select(i => $"agent-{i:00}")]);
        model.SetQuestions([Ask("q1", "agent-01", "Bash: git grep -n recipients -- src/AgentTeam.Server/wwwroot", 3), Ask("q2", "agent-02", "Bash: ls", 2)]);
        using var screen = Show(width, height);
        for (var i = 0; i < 11; i++) screen.HandleKey(Key.CursorDown);

        var rows = Rows();

        var title = Array.FindIndex(rows, l => l.Contains("FOR YOU (2)", StringComparison.Ordinal));
        Assert.True(title > 0, string.Join('\n', rows));
        Assert.Contains("agent-01: Bash", rows[title + 1], StringComparison.Ordinal);
        Assert.Contains("[y] yes  [n] no", rows[title + 2], StringComparison.Ordinal);
        Assert.Contains(rows, l => l.Contains("agent-12", StringComparison.Ordinal) && l.Contains('◀', StringComparison.Ordinal));
        Assert.All(rows, l => Assert.True(l.TrimEnd().Length <= width));
    }

    // ---- 2. y/n -------------------------------------------------------------------------------------------------

    [Fact] // the usual case: an agent asks again after its first question was answered, and the box was empty in between
    public void A_question_that_follows_an_empty_box_is_not_answered_by_a_late_key_either()
    {
        model.SetQuestions([Ask("q1", "be-dev", "Bash: ls", 4)]);
        using var screen = Show();
        screen.HandleKey(Key.Y);
        Assert.Equal([("q1", true)], answered);
        model.SetQuestions([]);
        screen.Refresh();
        time.Advance(TimeSpan.FromMilliseconds(500)); // the next poll
        model.SetQuestions([Ask("q2", "be-dev", "Bash: rm -r x", 0)]);
        screen.Refresh();

        screen.HandleKey(Key.Y); // the second half of a double press

        Assert.Equal([("q1", true)], answered);
    }

    [Fact]
    public void A_question_whose_request_is_not_on_screen_yet_is_not_approved()
    {
        model.SetQuestions([Ask("q1", "be-dev", null)]);
        using var screen = Show();
        Assert.Contains(Rows(), l => l.Contains("be-dev: Bash …", StringComparison.Ordinal));

        screen.HandleKey(Key.Y);

        Assert.Empty(answered);
    }

    [Theory]
    [InlineData(80, 24)]
    [InlineData(80, 15)]
    public void A_cut_request_is_not_approved_before_it_could_be_read(int width, int height)
    {
        model.SetQuestions([Ask("q1", "be-dev", "Bash: git status && git log --oneline --decorate --graph --all && rm -rf /home/fede/important")]);
        using var screen = Show(width, height);
        Assert.DoesNotContain(Rows(), l => l.Contains("rm -rf", StringComparison.Ordinal));

        screen.HandleKey(Key.Y);

        Assert.Empty(answered);
    }

    [Fact] // X asks "stop now?"; the y typed right behind it is meant for that question
    public void Y_typed_right_after_X_does_not_approve_a_permission_question()
    {
        model.SetQuestions([Ask("q1", "tester", "Bash: rm -r x")]);
        run = async confirm => new PaletteResult(await confirm("Stop be-dev now?") ? 0 : 1, "stopped");
        using var screen = Show();

        screen.HandleKey(new Key('X'));
        screen.HandleKey(Key.Y);

        Assert.Empty(answered);
    }

    // ---- 4. activity --------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("==== 5 passed, 1 error in 0.12s ====")]
    [InlineData("5 passed\nerror: coverage below the limit")]
    public void A_test_command_that_failed_is_not_shown_as_only_passed(string output)
    {
        var files = RunnerFiles.For(dirs.DataDir, "p1", "be-dev", time);
        files.EnsureDirectory();
        files.WriteAgent(new RunnerAgent("p1", "http://s", new AgentSpec { Name = "be-dev", Role = "dev", Cli = "claude", Workdir = "/w" }));
        files.LogCli(1, new JsonObject
        {
            ["type"] = "assistant",
            ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_use", ["name"] = "Bash", ["input"] = new JsonObject { ["command"] = "pytest" } }) },
        }.ToJsonString(), stderr: false);
        files.LogCli(1, new JsonObject
        {
            ["type"] = "user",
            ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_result", ["content"] = "Exit code 1\n" + output, ["is_error"] = true }) },
        }.ToJsonString(), stderr: false);
        var log = new AgentLog(files);
        log.Poll();

        var last = log.Activities[^1];

        Assert.True(last.Kind == ActivityKind.Error || last.Text.Contains('✗', StringComparison.Ordinal), $"{last.Kind}: {last.Text}");
    }
}
