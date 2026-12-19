using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Cli.Console.Views;
using AgentTeam.Contracts;
using AgentTeam.Runner;
using Microsoft.Extensions.Time.Testing;

namespace AgentTeam.Cli.Tests.Console;

/// <summary>006 T057: small terminals (contracts/console-ui.md): under 80×20 one column, under 40×10 a notice only, never a crash.</summary>
public sealed class LayoutTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);

    static ConsoleModel Model(ConsoleView view)
    {
        var model = new ConsoleModel();
        model.SetProjects([new KnownProject("p1", "shop", "/w/shop", "http://s", T0)]);
        model.UpdateSnapshot("p1", s => s with
        {
            State = ProjectState.Online,
            Runners = [new RunnerView("p1", "be-dev", new RunnerStatusView(null, DisplayState.Stopped, null))],
            Board = new BoardViewDto
            {
                Project = new ProjectDto { Id = "p1", Name = "shop", CreatedAt = T0, Board = new BoardConfigDto() },
                GeneratedAt = T0,
                Tasks = [.. Enumerable.Range(1, 5).Select(i => Task($"T-{i}", $"Card number {i}", TaskState.Todo)),
                    Task("T-9", "Deploy", TaskState.Blocked)],
            },
        });
        model.View = view;
        return model;
    }

    static BoardTaskDto Task(string number, string title, TaskState state) => new()
    {
        Id = "id-" + number, Number = number, Title = title, Status = state, CreatedBy = "human", Version = 1, CreatedAt = T0, UpdatedAt = T0,
    };

    static string Draw(int width, int height, ConsoleView view)
    {
        using var h = ConsoleHarness.Create(width, height);
        var model = Model(view);
        using var screen = ConsoleScreen.For(h.App, model, new FakeTimeProvider(T0), new ScreenActions { Navigate = v => model.View = v });
        h.Begin(screen);
        return h.Render();
    }

    static readonly ConsoleView Project = new ConsoleView.Project("p1", ProjectPane.Agents);

    [Fact]
    public void A_wide_terminal_shows_the_board_columns_side_by_side()
    {
        var text = Draw(120, 40, Project);

        var header = text.Split('\n').First(l => l.Contains("todo (5)", StringComparison.Ordinal));
        Assert.Contains("blocked (1)", header, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(79, 24)]
    [InlineData(100, 19)]
    [InlineData(40, 10)]
    public void Under_80_by_20_the_board_columns_stack(int width, int height)
    {
        var text = Draw(width, height, Project);

        Assert.DoesNotContain(text.Split('\n'), l => l.Contains("todo (5)", StringComparison.Ordinal) && l.Contains("blocked", StringComparison.Ordinal));
        Assert.DoesNotContain(ConsoleScreen.TooSmallText, text, StringComparison.Ordinal);
    }

    [Fact]
    public void Stacked_columns_keep_every_column_and_trim_long_ones()
    {
        var text = Draw(100, 60, new ConsoleView.Project("p1", ProjectPane.Agents)); // wide, for comparison
        Assert.Contains("T-5 Card number 5", text, StringComparison.Ordinal);
        using var h = ConsoleHarness.Create(79, 60);
        var model = Model(Project);
        using var screen = ConsoleScreen.For(h.App, model, new FakeTimeProvider(T0), new ScreenActions { Navigate = v => model.View = v });
        h.Begin(screen);

        var stacked = h.Render();

        Assert.Contains("todo (5)", stacked, StringComparison.Ordinal);
        Assert.Contains("… 2 more", stacked, StringComparison.Ordinal);
        Assert.Contains("blocked (1)", stacked, StringComparison.Ordinal);
        Assert.Contains("T-9 Deploy", stacked, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(39, 24)]
    [InlineData(80, 9)]
    [InlineData(39, 9)]
    public void Under_40_by_10_only_a_notice_is_shown(int width, int height)
    {
        foreach (var view in new ConsoleView[] { ConsoleView.Overview, Project, new ConsoleView.Agent("p1", "be-dev", Raw: false) })
        {
            var text = Draw(width, height, view);

            Assert.Contains(ConsoleScreen.TooSmallText, text, StringComparison.Ordinal);
            Assert.DoesNotContain("shop", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Resizing_back_up_shows_the_view_again_at_the_next_refresh()
    {
        using var h = ConsoleHarness.Create(39, 9);
        var model = Model(Project);
        using var screen = ConsoleScreen.For(h.App, model, new FakeTimeProvider(T0), new ScreenActions { Navigate = v => model.View = v });
        h.Begin(screen);
        Assert.Contains(ConsoleScreen.TooSmallText, h.Render(), StringComparison.Ordinal);

        h.App.Driver!.SetScreenSize(120, 40);
        screen.Refresh();

        var text = h.Render();
        Assert.DoesNotContain(ConsoleScreen.TooSmallText, text, StringComparison.Ordinal);
        Assert.Contains("shop", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(79, 19)]
    [InlineData(39, 9)]
    [InlineData(10, 3)]
    [InlineData(1, 1)]
    public void Every_view_draws_at_any_size_without_throwing(int width, int height)
    {
        foreach (var view in new ConsoleView[] { ConsoleView.Overview, Project, new ConsoleView.Agent("p1", "be-dev", Raw: false) })
        {
            Assert.NotNull(Draw(width, height, view));
        }
    }
}
