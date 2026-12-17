using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console;
using AgentTeam.Cli.Console.Model;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.Testing;
using Terminal.Gui.Time;

namespace AgentTeam.Cli.Tests.Console;

/// <summary>006 T015: the console host's create → run → dispose loop (research R1), headless.</summary>
public class ConsoleHostTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);

    /// <summary>Headless applications; each one, once running, runs <paramref name="onRunning"/> on its UI thread.</summary>
    sealed class Apps(Action<IApplication> onRunning)
    {
        public List<IApplication> Created { get; } = [];

        public IApplication Create()
        {
            var app = Application.Create(new VirtualTimeProvider());
            app.Init("ansi");
            app.Driver!.SetScreenSize(80, 20);
            app.AddTimeout(TimeSpan.Zero, () =>
            {
                onRunning(app);
                return false;
            });
            Created.Add(app);
            return app;
        }
    }

    static string Screen(IApplication app)
    {
        app.LayoutAndDraw(forceRedraw: true);
        return app.Driver!.ToString() ?? "";
    }

    static Task<int> RunAsync(ConsoleHost host) => Task.Run(() => host.Run(TestContext.Current.CancellationToken))
        .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

    [Fact]
    public async Task The_empty_overview_shows_how_to_add_a_project_and_q_quits_with_0()
    {
        var screen = "";
        var apps = new Apps(app =>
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
        var apps = new Apps(app =>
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
    public async Task A_hand_off_disposes_the_application_runs_the_child_then_opens_a_new_one()
    {
        var model = new ConsoleModel();
        ConsoleHost host = null!;
        var steps = new List<string>();
        var apps = new Apps(app =>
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
        var apps = new Apps(_ => cts.Cancel());
        var host = new ConsoleHost(new ConsoleModel(), apps.Create);

        var exit = await Task.Run(() => host.Run(cts.Token)).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(0, exit);
    }

    [Fact]
    public async Task The_watcher_feeds_the_overview_and_y_answers_through_the_actions()
    {
        using var dirs = new TempDirs();
        Directory.CreateDirectory(Path.Combine(dirs.Project, ProjectConfig.DirectoryName));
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
        var env = Cli.Offline(dirs);
        var apps = new Apps(_ => { });
        var host = new ConsoleHost(model, apps.Create, services: ConsoleServices.For(env));
        var ct = TestContext.Current.CancellationToken;

        var run = Task.Run(() => host.Run(ct), ct);
        var app = await Eventually(() => apps.Created.FirstOrDefault(), ct);
        var screen = await ScreenWhen(app, s => s.Contains("be-dev [permission]", StringComparison.Ordinal), ct);
        app.Invoke(() => app.InjectKey(Key.Y));
        var answered = await ScreenWhen(app, s => s.Contains("Not answered: no human token", StringComparison.Ordinal), ct);
        app.Invoke(() => app.InjectKey(Key.Q));

        Assert.Equal(0, await run.WaitAsync(TimeSpan.FromSeconds(10), ct));
        Assert.Contains("shop · be-dev · Bash · … · ", screen, StringComparison.Ordinal);
        Assert.Contains("shop  connecting", answered, StringComparison.Ordinal);
    }

    static async Task<T> Eventually<T>(Func<T?> get, CancellationToken ct) where T : class
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        T? value;
        while ((value = get()) is null)
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out");
            await Task.Delay(20, ct);
        }
        return value;
    }

    /// <summary>Draws on the UI thread until the screen satisfies <paramref name="condition"/>.</summary>
    static async Task<string> ScreenWhen(IApplication app, Func<string, bool> condition, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        var last = "";
        while (DateTime.UtcNow < deadline)
        {
            var drawn = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            app.Invoke(() => drawn.TrySetResult(Screen(app)));
            last = await drawn.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            if (condition(last))
            {
                return last;
            }
            await Task.Delay(50, ct);
        }
        Assert.Fail($"screen never matched:\n{last}");
        return last;
    }

    [Fact]
    public void An_error_while_building_the_screen_disposes_the_application_before_it_propagates()
    {
        var apps = new Apps(_ => { });
        var host = new ConsoleHost(new ConsoleModel(), apps.Create, (_, _) => throw new InvalidOperationException("boom"));

        var error = Assert.Throws<InvalidOperationException>(() => host.Run(TestContext.Current.CancellationToken));

        Assert.Equal("boom", error.Message);
        Assert.Null(Assert.Single(apps.Created).Driver);
    }
}
