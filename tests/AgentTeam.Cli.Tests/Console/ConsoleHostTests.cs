using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console;
using AgentTeam.Cli.Console.Model;
using Terminal.Gui.Input;
using Terminal.Gui.Testing;
using static AgentTeam.Cli.Tests.Console.Headless;

namespace AgentTeam.Cli.Tests.Console;

/// <summary>006 T015/T025: the console host's create → run → dispose loop (research R1), headless.</summary>
public class ConsoleHostTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);

    static Task<int> RunAsync(ConsoleHost host) => Task.Run(() => host.Run(TestContext.Current.CancellationToken))
        .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

    [Fact]
    public async Task The_empty_overview_shows_how_to_add_a_project_and_q_quits_with_0()
    {
        var screen = "";
        var apps = new HeadlessApps(app =>
        {
            screen = Screen(app);
            app.InjectKey(Key.Q);
        });

        var exit = await RunAsync(new ConsoleHost(new ConsoleModel(), apps.Create));

        Assert.Equal(0, exit);
        Assert.Single(apps.Created);
        Assert.Contains("No projects yet.", screen, StringComparison.Ordinal);
        Assert.Contains("team console --add <folder>", screen, StringComparison.Ordinal);
        Assert.Contains("q quit", screen, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_overview_lists_the_known_projects()
    {
        var model = new ConsoleModel();
        model.SetProjects([new KnownProject("p1", "shop", "/work/shop", "http://127.0.0.1:5199", T0),
            new KnownProject("p2", "api", "/work/api", "http://127.0.0.1:5199", T0)]);
        var screen = "";
        var apps = new HeadlessApps(app =>
        {
            screen = Screen(app);
            app.InjectKey(Key.Q);
        });

        await RunAsync(new ConsoleHost(model, apps.Create));

        Assert.Contains("shop", screen, StringComparison.Ordinal);
        Assert.Contains("api", screen, StringComparison.Ordinal);
        Assert.DoesNotContain("No projects yet.", screen, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Navigation_rebuilds_the_screen_in_the_same_application()
    {
        var model = new ConsoleModel();
        model.SetProjects([new KnownProject("p1", "shop", "/work/shop", "http://127.0.0.1:5199", T0)]);
        var apps = new HeadlessApps();
        var ct = TestContext.Current.CancellationToken;
        var run = Task.Run(() => new ConsoleHost(model, apps.Create).Run(ct), ct);
        var app = await Eventually(() => apps.Created.FirstOrDefault(), ct);
        await ScreenWhen(app, s => s.Contains("Pending", StringComparison.Ordinal) || s.Contains("No pending", StringComparison.Ordinal), ct);

        Press(app, new Key('1'));
        var project = await ScreenWhen(app, s => s.Contains("AGENTS", StringComparison.Ordinal), ct);
        Press(app, Key.Esc);
        await ScreenWhen(app, s => s.Contains("No pending questions.", StringComparison.Ordinal), ct);
        Press(app, Key.Q);

        Assert.Equal(0, await run.WaitAsync(TimeSpan.FromSeconds(10), ct));
        Assert.Contains("FOR YOU (0)", project, StringComparison.Ordinal);
        Assert.Single(apps.Created);
    }

    /// <summary>T-41: the real dialog over the running console: it gets every key, and Enter or Esc only close it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Enter_opens_a_message_in_a_dialog_and_enter_or_esc_closes_it(bool esc)
    {
        var model = new ConsoleModel();
        model.SetProjects([new KnownProject("p1", "shop", "/work/shop", "http://127.0.0.1:5199", T0)]);
        model.UpdateSnapshot("p1", s => s with
        {
            Feed = [new AgentTeam.Contracts.MessageDto
            {
                Id = "m1", ProjectId = "p1", From = "architect", To = ["human"], Type = AgentTeam.Contracts.MessageType.Info, Thread = "t",
                Body = "first line\nsecond line", CreatedAt = T0,
            }],
        });
        var feed = new ConsoleView.Feed("p1");
        model.View = feed;
        var apps = new HeadlessApps();
        var ct = TestContext.Current.CancellationToken;
        var run = Task.Run(() => new ConsoleHost(model, apps.Create).Run(ct), ct);
        var app = await Eventually(() => apps.Created.FirstOrDefault(), ct);
        await ScreenWhen(app, s => s.Contains("first line ⏎ second line", StringComparison.Ordinal), ct);

        Press(app, Key.Enter);
        await ScreenWhen(app, s => s.Contains("Enter or Esc closes", StringComparison.Ordinal), ct);
        Press(app, new Key('o')); // not the console's overview key here
        Press(app, esc ? Key.Esc : Key.Enter);
        await ScreenWhen(app, s => !s.Contains("Enter or Esc closes", StringComparison.Ordinal) && s.Contains("FEED", StringComparison.Ordinal), ct);
        Assert.Equal(feed, model.View);
        Press(app, Key.Q);

        Assert.Equal(0, await run.WaitAsync(TimeSpan.FromSeconds(10), ct));
    }

    [Fact]
    public async Task A_hand_off_disposes_the_application_runs_the_child_then_opens_a_new_one()
    {
        var model = new ConsoleModel();
        ConsoleHost host = null!;
        var steps = new List<string>();
        var apps = new HeadlessApps(app =>
        {
            if (steps.Count == 0)
            {
                host.HandOff(() => steps.Add("child, first application disposed: " + (app.Driver is null)));
            }
            else
            {
                steps.Add("second application");
                app.InjectKey(Key.Q);
            }
        });
        host = new ConsoleHost(model, apps.Create);

        await RunAsync(host);

        Assert.Equal(["child, first application disposed: True", "second application"], steps);
        Assert.Equal(2, apps.Created.Count);
    }

    [Fact]
    public async Task Cancelling_stops_the_console_with_0()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var apps = new HeadlessApps(_ => cts.Cancel());
        var host = new ConsoleHost(new ConsoleModel(), apps.Create);

        var exit = await Task.Run(() => host.Run(cts.Token)).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(0, exit);
    }

    [Fact]
    public async Task The_watcher_feeds_the_overview_and_a_project_without_a_human_token_is_offline()
    {
        using var dirs = new TempDirs();
        new ProjectConfig { ProjectId = "p1", Name = "shop", Server = "http://127.0.0.1:5199" }.Save(dirs.Project);
        File.WriteAllText(AgentTeam.Cli.Runner.AgentsFile.PathIn(dirs.Project),
            """{"version":1,"agents":[{"name":"be-dev","role":"dev","cli":"claude"}]}""");
        var files = AgentTeam.Runner.RunnerFiles.For(dirs.DataDir, "p1", "be-dev");
        files.EnsureDirectory();
        files.WriteState(new AgentTeam.Runner.RunnerState
        {
            Agent = "be-dev", ProjectId = "p1", Cli = "claude", Pid = 1, State = AgentTeam.Runner.RunnerStatus.Running,
            Since = DateTimeOffset.UtcNow, SessionId = "5f0c2f4e-0000-4000-8000-000000000001",
        });
        files.WritePermission(new AgentTeam.Runner.PendingPermission("q1", "Bash", DateTimeOffset.UtcNow));
        using var live = files.TryLockRunner();
        var model = new ConsoleModel();
        model.SetProjects([new KnownProject("p1", "shop", dirs.Project, "http://127.0.0.1:5199", T0)]);
        var apps = new HeadlessApps();
        var host = new ConsoleHost(model, apps.Create, services: ConsoleServices.For(Cli.Offline(dirs)));
        var ct = TestContext.Current.CancellationToken;

        var run = Task.Run(() => host.Run(ct), ct);
        var app = await Eventually(() => apps.Created.FirstOrDefault(), ct);
        var screen = await ScreenWhen(app, s => s.Contains("be-dev [permission]", StringComparison.Ordinal)
            && s.Contains("offline", StringComparison.Ordinal), ct);
        await Task.Delay(ConsolePrompts.NewQuestionPause + TimeSpan.FromMilliseconds(100), ct); // a question that has just come up ignores y/n
        Press(app, Key.Y);
        var answered = await ScreenWhen(app, s => s.Contains("server offline", StringComparison.Ordinal), ct);
        Press(app, Key.Q);

        Assert.Equal(0, await run.WaitAsync(TimeSpan.FromSeconds(10), ct));
        Assert.Contains("shop · be-dev · Bash · … · ", screen, StringComparison.Ordinal);
        Assert.Contains("shop  offline (last known state): no human token", answered, StringComparison.Ordinal);
    }

    [Fact]
    public void An_error_while_building_the_screen_disposes_the_application_before_it_propagates()
    {
        var apps = new HeadlessApps();
        var host = new ConsoleHost(new ConsoleModel(), apps.Create, (_, _) => throw new InvalidOperationException("boom"));

        var error = Assert.Throws<InvalidOperationException>(() => host.Run(TestContext.Current.CancellationToken));

        Assert.Equal("boom", error.Message);
        Assert.Null(Assert.Single(apps.Created).Driver);
    }
}
