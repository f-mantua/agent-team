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

/// <summary>006 T029: project and agent views, headless (contracts/console-ui.md).</summary>
public sealed class ProjectViewTests : IDisposable
{
    static readonly DateTimeOffset T0 = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);

    readonly ConsoleHarness h = ConsoleHarness.Create(120, 40);
    readonly FakeTimeProvider time = new(T0);
    readonly ConsoleModel model = new();
    readonly TempDirs dirs = new();
    readonly List<(string Pid, string Agent)> attached = [];

    public ProjectViewTests()
    {
        model.SetProjects([new KnownProject("p1", "shop", "/w/shop", "http://s", T0), new KnownProject("p2", "api", "/w/api", "http://s", T0)]);
        model.UpdateSnapshot("p1", s => s with
        {
            State = ProjectState.Online,
            Runners =
            [
                Row("be-dev", RunnerStatus.Waiting, new LastTurn { StartedAt = T0.AddMinutes(-3), EndedAt = T0.AddMinutes(-2), Outcome = TurnOutcome.Ok, CostUsd = 0.42m }, ["m1", "m2"]),
                Row("fe-dev", null, null, []),
            ],
            Board = Board(),
            Feed = [Msg("m1", "be-dev", "first"), Msg("m2", "fe-dev", "second")],
            FeedHidden = 3,
        });
    }

    public void Dispose()
    {
        h.Dispose();
        dirs.Dispose();
    }

    static RunnerView Row(string agent, RunnerStatus? status, LastTurn? last, IReadOnlyList<string> pending) =>
        new("p1", agent, status is null
            ? new RunnerStatusView(null, DisplayState.Stopped, null)
            : new RunnerStatusView(new RunnerState
            {
                Agent = agent, ProjectId = "p1", Cli = "claude", Pid = 1, State = status.Value, Since = T0,
                SessionId = "s", SessionCreated = true, LastTurn = last, PendingMessages = pending,
            }, DisplayState.Waiting, null));

    static BoardTaskDto Task(string number, string title, TaskState state) => new()
    {
        Id = "id-" + number, Number = number, Title = title, Status = state, CreatedBy = "human", Version = 1,
        CreatedAt = T0, UpdatedAt = T0,
    };

    static BoardViewDto Board() => new()
    {
        Project = new ProjectDto { Id = "p1", Name = "shop", CreatedAt = T0, Board = new BoardConfigDto() },
        GeneratedAt = T0,
        Tasks = [Task("T-1", "Login page", TaskState.Todo), Task("T-2", "API auth", TaskState.Doing),
            Task("T-3", "Review CSS", TaskState.Review), Task("T-4", "Setup CI", TaskState.Done), Task("T-5", "Deploy", TaskState.Blocked)],
    };

    static MessageDto Msg(string id, string from, string body) => new()
    {
        Id = id, ProjectId = "p1", From = from, To = ["human"], Type = MessageType.Info, Thread = "t", Body = body, CreatedAt = T0,
    };

    ConsoleScreen Show()
    {
        var actions = new ScreenActions
        {
            Navigate = v => model.View = v,
            Attach = (pid, agent) => attached.Add((pid, agent)),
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
    public void The_project_view_shows_agents_board_columns_and_the_feed_newest_last()
    {
        model.View = new ConsoleView.Project("p1", ProjectPane.Agents);
        using var screen = Show();

        var text = h.Render();

        Assert.Contains("shop  online", text, StringComparison.Ordinal);
        var ended = T0.AddMinutes(-2).ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains($"be-dev [waiting]  last ok {ended}", text, StringComparison.Ordinal);
        Assert.Contains("≈$0.42", text, StringComparison.Ordinal);
        Assert.Contains("queued 2", text, StringComparison.Ordinal);
        Assert.Contains("fe-dev [stopped]", text, StringComparison.Ordinal);
        foreach (var column in new[] { "todo", "doing", "review", "done", "blocked" })
        {
            Assert.Contains(column, text, StringComparison.Ordinal);
        }
        Assert.Contains("T-1 Login page", text, StringComparison.Ordinal);
        Assert.Contains("T-5 Deploy", text, StringComparison.Ordinal);
        Assert.Contains("3 more", text, StringComparison.Ordinal);
        Assert.True(text.IndexOf("first", StringComparison.Ordinal) < text.IndexOf("second", StringComparison.Ordinal));
    }

    [Fact]
    public void Number_keys_and_p_switch_project_and_o_and_esc_go_back()
    {
        using var screen = Show();

        Assert.True(screen.HandleKey(new Key('2')));
        Assert.Equal(new ConsoleView.Project("p2", ProjectPane.Agents), model.View);
        Assert.True(screen.HandleKey(new Key('p')));
        Assert.Equal(new ConsoleView.Project("p1", ProjectPane.Agents), model.View); // wraps around
        Assert.True(screen.HandleKey(new Key('o')));
        Assert.Equal(ConsoleView.Overview, model.View);
        screen.HandleKey(new Key('1'));
        Assert.True(screen.HandleKey(Key.Esc));
        Assert.Equal(ConsoleView.Overview, model.View);
    }

    [Fact]
    public void A_number_past_the_last_project_does_nothing()
    {
        using var screen = Show();

        screen.HandleKey(new Key('9'));

        Assert.Equal(ConsoleView.Overview, model.View);
    }

    [Fact]
    public void Arrows_select_an_agent_l_opens_its_log_and_enter_attaches()
    {
        model.View = new ConsoleView.Project("p1", ProjectPane.Agents);
        using var screen = Show();

        screen.HandleKey(Key.CursorDown);
        Assert.True(screen.HandleKey(Key.Enter));
        Assert.Equal([("p1", "fe-dev")], attached);
        Assert.True(screen.HandleKey(new Key('l')));

        Assert.Equal(new ConsoleView.Agent("p1", "fe-dev", Raw: false), model.View);
    }

    [Fact]
    public void The_agent_view_shows_the_log_r_toggles_raw_and_esc_goes_back_to_the_project()
    {
        model.View = new ConsoleView.Agent("p1", "be-dev", Raw: false);
        using var screen = Show();

        var readable = h.Render();
        Assert.Contains("be-dev · shop", readable, StringComparison.Ordinal);
        Assert.Contains("turn 1 started (1 message", readable, StringComparison.Ordinal);

        Assert.True(screen.HandleKey(new Key('r')));
        Assert.Equal(new ConsoleView.Agent("p1", "be-dev", Raw: true), model.View);
        var raw = h.Render();
        Assert.Contains("be-dev · shop  (raw)", raw, StringComparison.Ordinal);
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

        Assert.Contains("shop  offline (last known state): connection refused", text, StringComparison.Ordinal);
        Assert.Contains("T-1 Login page", text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_overview_labels_an_offline_project_too()
    {
        model.UpdateSnapshot("p1", s => s with { State = ProjectState.Offline });
        using var screen = Show();

        Assert.Contains("shop  offline (last known state)", h.Render(), StringComparison.Ordinal);
    }
}
