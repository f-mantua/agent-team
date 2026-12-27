using System.Globalization;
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

/// <summary>T-41: the project screen built around the agents (contracts/console-ui.md "Project view"), headless.</summary>
public sealed class AgentsScreenTests : IDisposable
{
    static readonly DateTimeOffset T0 = new(2026, 12, 27, 20, 14, 0, TimeSpan.Zero);
    static readonly ConsoleView Project = new ConsoleView.Project("p1", ProjectPane.Agents);

    readonly FakeTimeProvider time = new(T0);
    readonly ConsoleModel model = new();
    readonly TempDirs dirs = new();
    readonly ScriptedDialogs dialogs = new();
    readonly List<string> attached = [];
    readonly List<(string QuestionId, bool Yes)> answered = [];
    readonly List<ConsoleView> visited = [];
    ConsoleHarness? h;

    public AgentsScreenTests()
    {
        model.SetProjects([new KnownProject("p1", "shop", "/w/shop", "http://s", T0), new KnownProject("p2", "api", "/w/api", "http://s", T0)]);
        model.UpdateSnapshot("p1", s => s with
        {
            State = ProjectState.Online,
            Runners = [Row("fe-dev", DisplayState.Running, "codex"), Row("be-dev", DisplayState.Running), Row("tester", DisplayState.Waiting)],
            Board = new BoardViewDto
            {
                Project = new ProjectDto { Id = "p1", Name = "shop", CreatedAt = T0, Board = new BoardConfigDto() },
                GeneratedAt = T0,
                Tasks = [Card("T-39", TaskState.Doing, "fe-dev"), Card("T-40", TaskState.Doing, "be-dev@default"), Card("T-7", TaskState.Todo, "tester")],
            },
        });
        model.View = Project;
    }

    public void Dispose()
    {
        h?.Dispose();
        dirs.Dispose();
    }

    static RunnerView Row(string agent, DisplayState display, string cli = "claude") => new("p1", agent, new RunnerStatusView(new RunnerState
    {
        Agent = agent, ProjectId = "p1", Cli = cli, Pid = 1, State = RunnerStatus.Running, Since = T0.AddMinutes(-3), SessionId = "s",
    }, display, null));

    static BoardTaskDto Card(string number, TaskState state, string assignee) => new()
    {
        Id = "id-" + number, Number = number, Title = "Card title " + number, Status = state, Assignee = assignee, CreatedBy = "human", Version = 1,
        CreatedAt = T0, UpdatedAt = T0,
    };

    static MessageDto Msg(string id, string from, string to, string body, int minute) => new()
    {
        Id = id, ProjectId = "p1", From = from, To = [to], Type = MessageType.Info, Thread = "t", Body = body, CreatedAt = T0.AddMinutes(minute),
    };

    static PendingQuestion Ask(string id, string agent, string request, int minutesAgo) =>
        new("p1", agent, id, "Bash", request, T0.AddMinutes(-minutesAgo), T0.AddMinutes(15 - minutesAgo));

    void Runners(params RunnerView[] rows) => model.UpdateSnapshot("p1", s => s with { Runners = rows });

    void Feed(params MessageDto[] messages) => model.UpdateSnapshot("p1", s => s with { Feed = messages });

    AgentLog Log(string agent)
    {
        var clock = new FakeTimeProvider(T0.AddMinutes(-7));
        var files = RunnerFiles.For(dirs.DataDir, "p1", agent, clock);
        if (files.LogFiles().Count == 0)
        {
            files.EnsureDirectory();
            files.WriteAgent(new RunnerAgent("p1", "http://s", new AgentSpec { Name = agent, Role = "dev", Cli = "claude", Workdir = "/w" }));
            files.LogEvent("turn_start", new JsonObject { ["turn"] = 1, ["messages"] = new JsonArray("01A") });
            files.LogCli(1, ToolUse("Bash", "command", $"git status # {agent}"), stderr: false);
            files.LogCli(1, ToolUse("Edit", "file_path", "/w/src/writer_new.js"), stderr: false);
        }
        return new AgentLog(files);
    }

    static string ToolUse(string tool, string argument, string value) => new JsonObject
    {
        ["type"] = "assistant",
        ["message"] = new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_use", ["name"] = tool, ["input"] = new JsonObject { [argument] = value } }),
        },
    }.ToJsonString();

    ConsoleScreen Show(int width = 140, int height = 40)
    {
        h?.Dispose();
        h = ConsoleHarness.Create(width, height);
        var screen = ConsoleScreen.For(h.App, model, time, new ScreenActions
        {
            Navigate = v =>
            {
                visited.Add(v);
                model.View = v;
            },
            Attach = (_, agent) => attached.Add(agent),
            Dialogs = dialogs,
            OpenLog = (_, agent) => Log(agent),
            Answer = (q, yes) =>
            {
                answered.Add((q.QuestionId, yes));
                return Task.FromResult(new ActionResult(true, "Answered."));
            },
        });
        h.Begin(screen);
        return screen;
    }

    string[] Rows()
    {
        var text = h!.Render();
        TestContext.Current.TestOutputHelper?.WriteLine(text);
        return text.Split('\n');
    }

    string Row(string text) => Rows().First(l => l.Contains(text, StringComparison.Ordinal));

    string? Selected => model.Selection.Get(ConsoleModel.AgentList("p1"));

    // ---- layout -------------------------------------------------------------------------------------------------

    [Fact]
    public void At_140_columns_agents_with_state_task_and_cli_are_beside_the_activity_of_the_selected_one()
    {
        Feed(Msg("m1", "architect@default", "fe-dev", "Build the login page", -6));
        using var screen = Show();

        var rows = Rows();

        var first = rows.First(l => l.Contains("1 ● fe-dev", StringComparison.Ordinal));
        Assert.Contains("run", first, StringComparison.Ordinal);
        Assert.Contains("◀", first, StringComparison.Ordinal);
        Assert.Contains(rows, l => l.Contains("fe-dev · codex · running for 3m · T-39", StringComparison.Ordinal));
        Assert.Contains(rows, l => l.Contains("T-40  claude", StringComparison.Ordinal));
        Assert.Contains(rows, l => l.Contains("3 ○ tester", StringComparison.Ordinal) && l.Contains("wait", StringComparison.Ordinal));
        Assert.DoesNotContain(rows, l => l.Contains("T-7", StringComparison.Ordinal)); // not in doing
        Assert.Contains(rows, l => l.Contains("← architect: Build the login page", StringComparison.Ordinal));
        Assert.Contains(rows, l => l.Contains("$ git status # fe-dev", StringComparison.Ordinal));
        Assert.Contains(rows, l => l.Contains("✎ writer_new.js", StringComparison.Ordinal)); // the underscore is text, not a hot key
        Assert.Contains("shop ● online", rows[0], StringComparison.Ordinal);
        Assert.Contains(T0.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture), rows[0], StringComparison.Ordinal);
        Assert.All(rows.Where(l => l.Length > 0), l => Assert.True(l.TrimEnd().Length <= 140));
    }

    [Fact]
    public void At_80_columns_the_left_pane_shrinks_to_number_dot_and_name_and_everything_still_fits()
    {
        Feed(Msg("m1", "architect", "fe-dev", "Build the login page", -6));
        model.SetQuestions([Ask("q1", "be-dev", "Bash: git grep -n recipients", 1)]);
        using var screen = Show(80, 24);

        var rows = Rows();

        var tester = rows.First(l => l.Contains("3 ○ tester", StringComparison.Ordinal));
        Assert.DoesNotContain("wait", tester, StringComparison.Ordinal);
        Assert.DoesNotContain(rows, l => l.Contains("T-40", StringComparison.Ordinal)); // be-dev is not selected
        Assert.Contains(rows, l => l.Contains("fe-dev · codex · running for 3m · T-39", StringComparison.Ordinal));
        Assert.Contains(rows, l => l.Contains("← architect: Build the login page", StringComparison.Ordinal));
        Assert.Contains(rows, l => l.Contains("FOR YOU (1)", StringComparison.Ordinal));
        Assert.Contains(rows, l => l.Contains("[y] yes", StringComparison.Ordinal));
        var text = string.Join('\n', rows);
        foreach (var hint in new[] { "1-9/Tab agent", "↵ detail", "m message", "d directive", "y/n permission", "a attach", "s/x/R start/stop/restart", "? help", "q quit" })
        {
            Assert.Contains(hint, text, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(80, 24)]
    [InlineData(140, 40)]
    public void The_board_and_the_feed_are_not_on_the_project_screen(int width, int height)
    {
        Feed(Msg("m1", "architect", "human", "for the human only", -6));
        using var screen = Show(width, height);

        var text = string.Join('\n', Rows());

        Assert.DoesNotContain("Card title", text, StringComparison.Ordinal);
        Assert.DoesNotContain("todo", text, StringComparison.Ordinal);
        Assert.DoesNotContain("for the human only", text, StringComparison.Ordinal);
    }

    [Fact]
    public void More_agents_than_rows_scroll_with_the_selection_and_keep_the_for_you_box()
    {
        Runners([.. Enumerable.Range(1, 30).Select(i => Row($"agent-{i}", DisplayState.Waiting))]);
        model.SetQuestions([Ask("q1", "agent-3", "Bash: ls", 1)]);
        using var screen = Show(120, 24);

        for (var i = 0; i < 24; i++)
        {
            screen.HandleKey(Key.CursorDown);
        }

        Assert.Contains("◀", Row("○ agent-25 "), StringComparison.Ordinal);
        Assert.Contains("FOR YOU (1)", Row("FOR YOU"), StringComparison.Ordinal);
        Assert.Contains("[y] yes", Row("[y]"), StringComparison.Ordinal);
    }

    [Fact]
    public void The_dot_and_the_permission_mark_have_their_colours()
    {
        Runners(Row("run-1", DisplayState.Running), Row("wait-1", DisplayState.Waiting), Row("fail-1", DisplayState.Failed), Row("stop-1", DisplayState.Stopped));
        model.SetQuestions([Ask("q1", "run-1", "Bash: ls", 1)]);
        using var screen = Show();
        var rows = Rows();

        var colours = new[] { "run-1", "wait-1", "fail-1", "stop-1" }.Select(name =>
        {
            var row = Array.FindIndex(rows, l => l.Contains(" " + name + "  ", StringComparison.Ordinal));
            return Colour(row, rows[row].IndexOfAny(['●', '○']));
        }).ToList();

        Assert.Equal(4, colours.Distinct().Count());
        var asking = Array.FindIndex(rows, l => l.Contains("● run-1 ", StringComparison.Ordinal));
        var mark = rows[asking].IndexOf('⚠', StringComparison.Ordinal);
        Assert.True(mark > 0, rows[asking]);
        Assert.DoesNotContain(Colour(asking, mark), colours);
    }

    object Colour(int row, int column) => h!.App.Driver!.Contents![row, column].Attribute!.Value.Foreground;

    /// <summary>The scene of the approved mockup, whole: run with `--output Detailed` to see it.</summary>
    [Theory]
    [InlineData(80)]
    [InlineData(140)]
    public void The_scene_of_the_approved_mockup_in_time_order(int width)
    {
        var clock = new FakeTimeProvider(T0.AddMinutes(-7));
        var files = RunnerFiles.For(dirs.DataDir, "p1", "be-dev", clock);
        files.EnsureDirectory();
        files.WriteAgent(new RunnerAgent("p1", "http://s", new AgentSpec { Name = "be-dev", Role = "dev", Cli = "claude", Workdir = "/w" }));
        foreach (var line in new[]
        {
            ToolUse("Bash", "command", "git fetch origin main"), ToolUse("Edit", "file_path", "/w/board/index.html"),
            ToolUse("Bash", "command", "dotnet test --project tests/AgentTeam.Board.Tests"),
            """{"type":"user","message":{"content":[{"type":"tool_result","content":"total: 110\n  failed: 1\n  succeeded: 109"}]}}""",
        })
        {
            files.LogCli(1, line, stderr: false);
            clock.Advance(TimeSpan.FromMinutes(1.5));
        }
        Feed(Msg("m1", "architect@default", "be-dev", "T-40: board, recipients of a directive are chosen from a list\nBranch: feat/t40", -8));
        model.SetQuestions([Ask("q1", "be-dev", "Bash: git grep -n recipients -- src/AgentTeam.Server/wwwroot", 1)]);
        using var screen = Show(width, 24);
        screen.HandleKey(new Key('2'));

        var rows = Rows();

        string[] expected = ["← architect: T-40: board", "$ git fetch origin main", "✎ index.html", "$ dotnet test", "✓ 109 passed  ✗ 1 failed", "⚠ permission: Bash: git grep"];
        var at = expected.Select(e => Array.FindIndex(rows, l => l.Contains(e, StringComparison.Ordinal))).ToList();
        Assert.DoesNotContain(-1, at);
        Assert.Equal(at.Order(), at);
        Assert.Contains("[↵]", rows[at[^1]], StringComparison.Ordinal);
    }

    // ---- switching agents ---------------------------------------------------------------------------------------

    [Fact]
    public void Digits_tab_and_arrows_switch_the_agent_and_its_activity_follows()
    {
        using var screen = Show();
        Assert.Equal("fe-dev", Selected);

        Assert.True(screen.HandleKey(new Key('3')));
        Assert.Equal("tester", Selected);
        Assert.Contains("$ git status # tester", Row("git status"), StringComparison.Ordinal);
        screen.HandleKey(Key.Tab);
        Assert.Equal("fe-dev", Selected); // wraps around
        screen.HandleKey(Key.Tab.WithShift);
        Assert.Equal("tester", Selected);
        screen.HandleKey(Key.CursorUp);
        Assert.Equal("be-dev", Selected);
        screen.HandleKey(Key.CursorDown);
        Assert.Equal("tester", Selected);
        screen.HandleKey(new Key('9')); // no such agent
        Assert.Equal("tester", Selected);
        Assert.Empty(visited); // digits never change project here
    }

    [Fact]
    public void The_selection_survives_refreshes_and_runners_that_come_and_go()
    {
        using var screen = Show();
        screen.HandleKey(new Key('2'));

        Runners(Row("aaa", DisplayState.Running), Row("fe-dev", DisplayState.Running), Row("be-dev", DisplayState.Stopped), Row("tester", DisplayState.Waiting));
        screen.Refresh();
        Assert.Equal("be-dev", Selected);
        Assert.Contains("◀", Row("3 ○ be-dev"), StringComparison.Ordinal);
        Runners(Row("be-dev", DisplayState.Running));
        screen.Refresh();

        Assert.Equal("be-dev", Selected);
        Assert.Contains("◀", Row("1 ● be-dev"), StringComparison.Ordinal);
    }

    [Fact]
    public void In_the_agent_view_digits_and_tab_open_the_other_agent_and_esc_returns_with_it_selected()
    {
        model.View = new ConsoleView.Agent("p1", "fe-dev", Raw: false);
        using (var detail = Show())
        {
            Assert.True(detail.HandleKey(new Key('2')));
            Assert.Equal(new ConsoleView.Agent("p1", "be-dev", Raw: false), model.View);
        }
        using (var other = Show())
        {
            other.HandleKey(Key.Tab);
            Assert.Equal(new ConsoleView.Agent("p1", "tester", Raw: false), model.View);
        }
        using (var last = Show())
        {
            last.HandleKey(Key.Esc);
        }

        using var screen = Show();
        Assert.Equal("tester", Selected);
    }

    // ---- Enter and attach ---------------------------------------------------------------------------------------

    [Fact]
    public void Enter_opens_the_marked_message_and_never_attaches()
    {
        Feed(Msg("m1", "architect", "fe-dev", "older", -6), Msg("m2", "architect", "fe-dev", "first line\nsecond line", -5));
        using var screen = Show();
        Assert.Contains("[↵]", Row("first line"), StringComparison.Ordinal);
        Assert.DoesNotContain("[↵]", Row("older"), StringComparison.Ordinal);

        Assert.True(screen.HandleKey(Key.Enter));

        var (title, text) = Assert.Single(dialogs.Shown);
        Assert.Contains("architect", title, StringComparison.Ordinal);
        Assert.Contains("first line\nsecond line", text, StringComparison.Ordinal);
        Assert.Empty(attached);
        Assert.Empty(visited);
    }

    [Fact]
    public void Enter_without_a_message_on_screen_opens_the_agent_view_and_never_attaches()
    {
        using var screen = Show();

        screen.HandleKey(Key.Enter);

        Assert.Equal(new ConsoleView.Agent("p1", "fe-dev", Raw: false), model.View);
        Assert.Empty(attached);
        Assert.Empty(dialogs.Shown);
    }

    [Fact]
    public void In_the_agent_view_enter_opens_the_selected_line_and_only_a_attaches()
    {
        model.View = new ConsoleView.Agent("p1", "fe-dev", Raw: false);
        Feed(Msg("m1", "architect", "fe-dev", "build\nit", 1));
        using var screen = Show();

        screen.HandleKey(Key.Enter); // the newest line
        screen.HandleKey(Key.CursorUp);
        screen.HandleKey(Key.Enter); // the edit before it

        Assert.Equal(2, dialogs.Shown.Count);
        Assert.Contains("build\nit", dialogs.Shown[0].Text, StringComparison.Ordinal);
        Assert.Contains("/w/src/writer_new.js", dialogs.Shown[1].Text, StringComparison.Ordinal);
        Assert.Empty(attached);
        screen.HandleKey(new Key('a'));
        Assert.Equal(["fe-dev"], attached);
    }

    [Fact]
    public void A_attaches_to_the_selected_agent_and_capital_a_adds_one()
    {
        using var screen = Show();

        screen.HandleKey(new Key('2'));
        Assert.True(screen.HandleKey(new Key('a')));

        Assert.Equal(["be-dev"], attached);
        Assert.Empty(dialogs.AddAgentAsked);
    }

    // ---- For you ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData('y', true)]
    [InlineData('n', false)]
    public void Y_and_n_answer_the_first_pending_question_whichever_agent_is_selected(char key, bool yes)
    {
        model.SetQuestions([Ask("q2", "tester", "Bash: rm x", 1), Ask("q1", "be-dev", "Bash: git grep -n recipients", 4),
            new PendingQuestion("p2", "qa", "q0", "Bash", "other project", T0.AddMinutes(-9), T0.AddMinutes(6))]);
        using var screen = Show();
        screen.HandleKey(new Key('3')); // tester
        var rows = Rows();
        Assert.Contains(rows, l => l.Contains("FOR YOU (2)", StringComparison.Ordinal));
        Assert.Contains(rows, l => l.Contains("be-dev: Bash: git grep", StringComparison.Ordinal));
        Assert.DoesNotContain(rows, l => l.Contains("other project", StringComparison.Ordinal));

        Assert.True(screen.HandleKey(new Key(key)));

        Assert.Equal([("q1", yes)], answered);
    }

    [Fact]
    public void Without_questions_the_box_is_still_there_and_y_answers_nothing()
    {
        using var screen = Show();

        Assert.Contains("FOR YOU (0)", Row("FOR YOU"), StringComparison.Ordinal);
        screen.HandleKey(Key.Y);

        Assert.Empty(answered);
    }

    [Fact]
    public void A_question_that_takes_the_place_of_another_is_not_answered_for_one_second()
    {
        model.SetQuestions([Ask("q1", "be-dev", "Bash: ls", 4), Ask("q2", "tester", "Bash: rm -r x", 1)]);
        using var screen = Show();

        model.SetQuestions([Ask("q2", "tester", "Bash: rm -r x", 1)]); // answered elsewhere
        screen.Refresh();
        screen.HandleKey(Key.Y);
        Assert.Empty(answered);
        time.Advance(TimeSpan.FromSeconds(1));
        screen.HandleKey(Key.Y);

        Assert.Equal([("q2", true)], answered);
    }

    [Fact]
    public void An_offline_project_answers_nothing_and_says_why()
    {
        model.UpdateSnapshot("p1", s => s with { State = ProjectState.Offline });
        model.SetQuestions([Ask("q1", "be-dev", "Bash: ls", 1)]);
        using var screen = Show();

        screen.HandleKey(Key.Y);

        Assert.Empty(answered);
        Assert.Contains("server offline", string.Join('\n', Rows()), StringComparison.Ordinal);
    }

    // ---- one line per message -----------------------------------------------------------------------------------

    [Theory]
    [InlineData(80, 24)]
    [InlineData(140, 40)]
    public void A_long_multi_line_message_takes_one_line_cut_to_the_pane(int width, int height)
    {
        Feed(Msg("m1", "architect", "fe-dev", "line one\nline two " + new string('x', 400) + "\nTHE-END", -6));
        using var screen = Show(width, height);

        var rows = Rows();

        var row = Assert.Single(rows, l => l.Contains("line one", StringComparison.Ordinal));
        Assert.Contains("line one ⏎ line two", row, StringComparison.Ordinal);
        Assert.Contains("… [↵]", row, StringComparison.Ordinal);
        Assert.Equal(width, row.TrimEnd().Length);
        Assert.DoesNotContain(rows, l => l != row && l.Contains("xxx", StringComparison.Ordinal));
        Assert.DoesNotContain(rows, l => l.Contains("THE-END", StringComparison.Ordinal));
    }

    [Fact]
    public void Wide_characters_are_cut_by_columns_not_by_characters()
    {
        Feed(Msg("m1", "architect", "fe-dev", string.Concat(Enumerable.Repeat("漢字", 100)), -6));
        using var screen = Show(80, 24);

        Assert.Contains("… ", Row("architect:"), StringComparison.Ordinal);
        Assert.Contains("[↵]", Row("architect:"), StringComparison.Ordinal);
    }

    [Fact]
    public void R_shows_the_raw_json_lines_and_back()
    {
        using var screen = Show();

        screen.HandleKey(new Key('r'));
        var raw = string.Join('\n', Rows());
        Assert.Contains("{\"", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("$ git status", raw, StringComparison.Ordinal);
        screen.HandleKey(new Key('r'));

        Assert.Contains("$ git status # fe-dev", string.Join('\n', Rows()), StringComparison.Ordinal);
    }

    // ---- the feed view ------------------------------------------------------------------------------------------

    [Fact]
    public void F_opens_the_feed_one_line_per_message_enter_opens_one_and_esc_goes_back()
    {
        Feed(Msg("m1", "be-dev", "human", "first\nmore of it", -6), Msg("m2", "fe-dev", "human", "second", -5));
        model.UpdateSnapshot("p1", s => s with { FeedHidden = 3 });
        using (var project = Show())
        {
            Assert.True(project.HandleKey(new Key('f')));
        }
        Assert.Equal(new ConsoleView.Feed("p1"), model.View);
        using var feed = Show(80, 24);
        var rows = Rows();
        Assert.Contains(rows, l => l.Contains("3 more", StringComparison.Ordinal));
        var first = Array.FindIndex(rows, l => l.Contains("be-dev → human: first ⏎ more of it", StringComparison.Ordinal));
        Assert.Equal(first + 1, Array.FindIndex(rows, l => l.Contains("> ", StringComparison.Ordinal) && l.Contains("second", StringComparison.Ordinal)));

        feed.HandleKey(Key.CursorUp);
        feed.HandleKey(Key.Enter);
        Assert.Contains("first\nmore of it", Assert.Single(dialogs.Shown).Text, StringComparison.Ordinal);
        feed.HandleKey(new Key('2')); // numbers nothing here
        Assert.Equal(new ConsoleView.Feed("p1"), model.View);
        feed.HandleKey(Key.Esc);

        Assert.Equal(Project, model.View);
    }
}
