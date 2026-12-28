using System.Text.Json.Nodes;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Cli.Console.Views;
using AgentTeam.Runner;
using Microsoft.Extensions.Time.Testing;
using Terminal.Gui.Input;

namespace AgentTeam.Cli.Tests.Console;

/// <summary>006 T029: moving between projects and views, and the agent view, headless (the project screen: AgentsScreenTests).</summary>
public sealed class ProjectViewTests : IDisposable
{
    static readonly DateTimeOffset T0 = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);

    readonly ConsoleHarness h = ConsoleHarness.Create(120, 40);
    readonly FakeTimeProvider time = new(T0);
    readonly ConsoleModel model = new();
    readonly TempDirs dirs = new();

    public ProjectViewTests()
    {
        model.SetProjects([new KnownProject("p1", "shop", "/w/shop", "http://s", T0), new KnownProject("p2", "api", "/w/api", "http://s", T0)]);
        model.UpdateSnapshot("p1", s => s with
        {
            State = ProjectState.Online,
            Runners =
            [
                new RunnerView("p1", "be-dev", new RunnerStatusView(new RunnerState
                {
                    Agent = "be-dev", ProjectId = "p1", Cli = "claude", Pid = 1, State = RunnerStatus.Waiting, Since = T0,
                    SessionId = "s", SessionCreated = true, PendingMessages = ["m1", "m2"],
                    LastTurn = new LastTurn { StartedAt = T0.AddMinutes(-3), EndedAt = T0.AddMinutes(-2), Outcome = TurnOutcome.Ok, CostUsd = 0.42m },
                }, DisplayState.Waiting, null)),
                new RunnerView("p1", "fe-dev", new RunnerStatusView(null, DisplayState.Stopped, null)),
            ],
        });
    }

    public void Dispose()
    {
        h.Dispose();
        dirs.Dispose();
    }

    ConsoleScreen Show()
    {
        var actions = new ScreenActions
        {
            Navigate = v => model.View = v,
            OpenLog = (pid, agent) =>
            {
                var files = RunnerFiles.For(dirs.DataDir, pid, agent, time);
                files.EnsureDirectory();
                files.LogEvent("turn_start", new JsonObject { ["turn"] = 1, ["messages"] = new JsonArray("01A") });
                return new AgentLog(files);
            },
        };
        var screen = ConsoleScreen.For(h.App, model, time, actions);
        h.Begin(screen);
        return screen;
    }

    [Fact]
    public void On_the_overview_a_number_opens_its_project_and_one_past_the_last_does_nothing()
    {
        using var screen = Show();

        screen.HandleKey(new Key('9'));
        Assert.Equal(ConsoleView.Overview, model.View);
        Assert.True(screen.HandleKey(new Key('2')));

        Assert.Equal(new ConsoleView.Project("p2", ProjectPane.Agents), model.View);
    }

    [Fact]
    public void In_a_project_p_goes_to_the_next_one_and_o_and_esc_to_the_overview()
    {
        model.View = new ConsoleView.Project("p2", ProjectPane.Agents);
        using var screen = Show();

        Assert.True(screen.HandleKey(new Key('p')));
        Assert.Equal(new ConsoleView.Project("p1", ProjectPane.Agents), model.View); // wraps around
        Assert.True(screen.HandleKey(new Key('o')));
        Assert.Equal(ConsoleView.Overview, model.View);
        model.View = new ConsoleView.Project("p2", ProjectPane.Agents);
        Assert.True(screen.HandleKey(Key.Esc));
        Assert.Equal(ConsoleView.Overview, model.View);
    }

    [Fact]
    public void L_opens_the_agent_view_of_the_selected_agent()
    {
        model.View = new ConsoleView.Project("p1", ProjectPane.Agents);
        using var screen = Show();

        screen.HandleKey(Key.CursorDown);
        Assert.True(screen.HandleKey(new Key('l')));

        Assert.Equal(new ConsoleView.Agent("p1", "fe-dev", Raw: false), model.View);
    }

    [Fact]
    public void The_agent_view_shows_the_last_turn_and_the_log_r_toggles_raw_and_esc_goes_back_to_the_project()
    {
        model.View = new ConsoleView.Agent("p1", "be-dev", Raw: false);
        using var screen = Show();

        var readable = h.Render();
        var ended = T0.AddMinutes(-2).ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains("be-dev · claude · waiting", readable, StringComparison.Ordinal);
        Assert.Contains($"last turn ok {ended} · ≈$0.42 · queued 2", readable, StringComparison.Ordinal);
        Assert.Contains("turn 1 started (1 message", readable, StringComparison.Ordinal);

        Assert.True(screen.HandleKey(new Key('r')));
        Assert.Equal(new ConsoleView.Agent("p1", "be-dev", Raw: true), model.View);
        var raw = h.Render();
        Assert.Contains("(raw)", raw, StringComparison.Ordinal);
        Assert.Contains("{\"", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("turn 1 started", raw, StringComparison.Ordinal);

        Assert.True(screen.HandleKey(Key.Esc));
        Assert.Equal(new ConsoleView.Project("p1", ProjectPane.Agents), model.View);
    }

    [Fact]
    public void An_offline_project_shows_its_last_state_labelled_offline()
    {
        model.UpdateSnapshot("p1", s => s with { State = ProjectState.Offline, Error = "connection refused" });
        model.View = new ConsoleView.Project("p1", ProjectPane.Agents);
        using var screen = Show();

        var text = h.Render();

        Assert.Contains("shop ○ offline (last known state): connection refused", text, StringComparison.Ordinal);
        Assert.Contains("1 ○ be-dev", text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_overview_labels_an_offline_project_too()
    {
        model.UpdateSnapshot("p1", s => s with { State = ProjectState.Offline });
        using var screen = Show();

        Assert.Contains("shop  offline (last known state)", h.Render(), StringComparison.Ordinal);
    }
}
