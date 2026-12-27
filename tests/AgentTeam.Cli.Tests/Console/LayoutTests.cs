using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Cli.Console.Views;
using AgentTeam.Contracts;
using AgentTeam.Runner;
using Microsoft.Extensions.Time.Testing;

namespace AgentTeam.Cli.Tests.Console;

/// <summary>006 T057, T-41: small terminals (contracts/console-ui.md "Size"): under 80 columns one column, under 40×10 a notice only, never a crash.</summary>
public sealed class LayoutTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);
    static readonly ConsoleView Project = new ConsoleView.Project("p1", ProjectPane.Agents);
    static readonly ConsoleView[] Views = [ConsoleView.Overview, Project, new ConsoleView.Agent("p1", "be-dev", Raw: false), new ConsoleView.Feed("p1")];

    static ConsoleModel Model(ConsoleView view)
    {
        var model = new ConsoleModel();
        model.SetProjects([new KnownProject("p1", "shop", "/w/shop", "http://s", T0)]);
        model.UpdateSnapshot("p1", s => s with
        {
            State = ProjectState.Online,
            Runners = [.. new[] { "be-dev", "fe-dev", "tester" }.Select(a => new RunnerView("p1", a, new RunnerStatusView(null, DisplayState.Stopped, null)))],
            Feed = [new MessageDto { Id = "m1", ProjectId = "p1", From = "architect", To = ["be-dev"], Type = MessageType.Info, Thread = "t", Body = "hello", CreatedAt = T0 }],
        });
        model.SetQuestions([new PendingQuestion("p1", "fe-dev", "q1", "Bash", "Bash: npm test", T0, T0.AddMinutes(15))]);
        model.View = view;
        return model;
    }

    static string Draw(int width, int height, ConsoleView view)
    {
        using var h = ConsoleHarness.Create(width, height);
        var model = Model(view);
        using var screen = ConsoleScreen.For(h.App, model, new FakeTimeProvider(T0), new ScreenActions { Navigate = v => model.View = v });
        h.Begin(screen);
        return h.Render();
    }

    static int Line(string text, string part) => Array.FindIndex(text.Split('\n'), l => l.Contains(part, StringComparison.Ordinal));

    [Theory]
    [InlineData(80, 24)]
    [InlineData(100, 19)]
    [InlineData(140, 12)]
    public void From_80_columns_the_agents_are_beside_the_activity(int width, int height)
    {
        var text = Draw(width, height, Project);

        Assert.Equal(Line(text, "AGENTS"), Line(text, "be-dev · stopped"));
        Assert.True(Line(text, "[y] yes") > 0, text);
    }

    [Theory]
    [InlineData(79, 24)]
    [InlineData(40, 10)]
    public void Under_80_columns_they_stack_with_the_agents_and_the_question_on_top(int width, int height)
    {
        var text = Draw(width, height, Project);

        Assert.DoesNotContain(ConsoleScreen.TooSmallText, text, StringComparison.Ordinal);
        Assert.True(Line(text, "AGENTS") >= 0 && Line(text, "be-dev: ") < 0, text);
        Assert.True(Line(text, "FOR YOU (1)") > Line(text, "AGENTS"), text);
        Assert.True(Line(text, "[y] yes") > Line(text, "fe-dev: Bash: npm test"), text);
        Assert.True(Line(text, "be-dev · stopped") is var header && (header < 0 || header > Line(text, "[y] yes")), text);
    }

    [Theory]
    [InlineData(39, 24)]
    [InlineData(80, 9)]
    [InlineData(39, 9)]
    public void Under_40_by_10_only_a_notice_is_shown(int width, int height)
    {
        foreach (var view in Views)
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
    [InlineData(80, 10)]
    [InlineData(79, 19)]
    [InlineData(40, 10)]
    [InlineData(39, 9)]
    [InlineData(10, 3)]
    [InlineData(1, 1)]
    public void Every_view_draws_at_any_size_without_throwing(int width, int height)
    {
        foreach (var view in Views)
        {
            Assert.NotNull(Draw(width, height, view));
        }
    }
}
