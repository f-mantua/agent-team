using System.Diagnostics;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Cli.Console.Views;
using AgentTeam.Contracts;
using AgentTeam.Runner;
using Microsoft.Extensions.Time.Testing;
using Terminal.Gui.Input;

namespace AgentTeam.Cli.Tests.Console;

/// <summary>
/// 006 T060 (SC-005): with 3 projects, 10 agents each and a feed of 300 messages a minute the console still reflects a
/// key within 200 ms (the median of many presses after a warm-up; real time, the budget is generous for a loaded machine).
/// Not beside the other tests of this project: they would be measured too.
/// </summary>
[CollectionDefinition(nameof(ResponsivenessTests), DisableParallelization = true)]
[Collection(nameof(ResponsivenessTests))]
public sealed class ResponsivenessTests : IDisposable
{
    static readonly DateTimeOffset T0 = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);
    static readonly TimeSpan Budget = TimeSpan.FromMilliseconds(200);

    readonly ConsoleHarness h = ConsoleHarness.Create(160, 50);
    readonly ConsoleModel model = new();
    readonly FakeTimeProvider time = new(T0);

    public void Dispose() => h.Dispose();

    ConsoleScreen Busy()
    {
        var projects = Enumerable.Range(1, 3).Select(i => new KnownProject($"p{i}", $"project-{i}", $"/w/p{i}", "http://s", T0)).ToList();
        model.SetProjects(projects);
        foreach (var p in projects)
        {
            var runners = Enumerable.Range(1, 10).Select(n => new RunnerView(p.ProjectId, $"agent-{n}",
                new RunnerStatusView(null, DisplayState.Waiting, null))).ToList();
            model.UpdateSnapshot(p.ProjectId, s => s with
            {
                State = ProjectState.Online,
                Runners = runners,
                Board = new BoardViewDto
                {
                    Project = new ProjectDto { Id = p.ProjectId, Name = p.Name, CreatedAt = T0, Board = new BoardConfigDto() },
                    GeneratedAt = T0,
                    Tasks = [.. Enumerable.Range(1, 40).Select(n => new BoardTaskDto
                    {
                        Id = $"id{n}", Number = $"T-{n}", Title = $"Task number {n}", Status = (TaskState)(n % 5), CreatedBy = "human",
                        Version = 1, CreatedAt = T0, UpdatedAt = T0,
                    })],
                },
                Feed = [.. Enumerable.Range(1, ProjectSnapshot.FeedLimit).Select(n => Message(p.ProjectId, n))],
            });
        }
        model.View = new ConsoleView.Project("p1", ProjectPane.Agents);
        var screen = ConsoleScreen.For(h.App, model, time, new ScreenActions { Navigate = v => model.View = v });
        h.Begin(screen);
        return screen;
    }

    static MessageDto Message(string projectId, int n) => new()
    {
        Id = $"m{n}", ProjectId = projectId, From = "agent-1", To = ["human"], Type = MessageType.Info, Thread = "t",
        Body = $"progress report number {n} with some text", CreatedAt = T0,
    };

    [Fact]
    public void A_key_is_reflected_on_screen_within_200_ms_while_the_feed_keeps_arriving()
    {
        using var screen = Busy();
        var times = new List<TimeSpan>();
        var arrow = Key.CursorDown;
        for (var i = 0; i < 60; i++)
        {
            // 300 messages a minute = 5 a second: this much arrives between two presses (500 ms apart).
            model.UpdateSnapshot("p1", s => s.WithFeed(s.Feed.Concat([Message("p1", 1000 + i), Message("p1", 2000 + i)])));
            var watch = Stopwatch.StartNew();
            screen.HandleKey(arrow = arrow == Key.CursorDown ? Key.CursorUp : Key.CursorDown);
            var text = h.Render();
            watch.Stop();
            Assert.Contains("agent-", text, StringComparison.Ordinal);
            if (i >= 10)
            {
                times.Add(watch.Elapsed); // after a warm-up
            }
        }

        var median = times.Order().ElementAt(times.Count / 2);
        Assert.True(median < Budget, $"median {median.TotalMilliseconds:0} ms for a key press and redraw (budget {Budget.TotalMilliseconds:0} ms)");
    }

    /// <summary>T-41: the live log is on the project screen, so a full one must not slow the keys down.</summary>
    [Fact]
    public void Switching_agents_with_full_logs_stays_within_the_budget()
    {
        using var dirs = new TempDirs();
        using (Busy())
        {
        }
        var opened = 0;
        using var screen = ConsoleScreen.For(h.App, model, time, new ScreenActions
        {
            Navigate = v => model.View = v,
            OpenLog = (pid, agent) =>
            {
                opened++;
                var files = RunnerFiles.For(dirs.DataDir, pid, agent, time);
                files.EnsureDirectory();
                for (var i = 0; i < AgentLog.MaxLines; i++)
                {
                    files.LogCli(1, $"{{\"type\":\"text\",\"text\":\"{i} {new string('x', 2000)}\"}}", stderr: false);
                }
                return new AgentLog(files);
            },
        });
        h.Begin(screen);
        var times = new List<TimeSpan>();

        for (var i = 0; i < 40; i++)
        {
            var watch = Stopwatch.StartNew();
            screen.HandleKey(new Key(i % 2 == 0 ? '2' : '1'));
            h.Render();
            watch.Stop();
            if (i >= 10)
            {
                times.Add(watch.Elapsed);
            }
        }

        Assert.Equal(2, opened); // an agent's log is opened once, then followed
        var median = times.Order().ElementAt(times.Count / 2);
        Assert.True(median < Budget, $"median {median.TotalMilliseconds:0} ms (budget {Budget.TotalMilliseconds:0} ms)");
    }

    [Fact]
    public void The_overview_of_three_busy_projects_redraws_within_the_budget()
    {
        using var screen = Busy();
        model.View = ConsoleView.Overview;
        using var overview = ConsoleScreen.For(h.App, model, time, new ScreenActions { Navigate = v => model.View = v });
        h.Begin(overview);
        var times = new List<TimeSpan>();

        for (var i = 0; i < 40; i++)
        {
            var watch = Stopwatch.StartNew();
            overview.HandleKey(Key.CursorDown);
            h.Render();
            watch.Stop();
            if (i >= 10)
            {
                times.Add(watch.Elapsed);
            }
        }

        Assert.True(times.Order().ElementAt(times.Count / 2) < Budget);
    }
}
