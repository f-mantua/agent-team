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

public sealed partial class AgentsScreenTests
{
    // ---- layout -------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(80)]
    [InlineData(140)]
    public void Attached_agents_show_the_held_count(int width)
    {
        var row = Row("fe-dev-2", DisplayState.Attached);
        Runners(row with { Status = row.Status with { State = row.Status.State! with { PendingMessages = ["a", "b"] } } });
        using var screen = Show(width);
        Assert.Contains("attach 2", Row("1 ● fe-dev-2"));
    }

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
}
