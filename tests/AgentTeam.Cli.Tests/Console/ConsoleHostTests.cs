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
    public void An_error_while_building_the_screen_disposes_the_application_before_it_propagates()
    {
        var apps = new Apps(_ => { });
        var host = new ConsoleHost(new ConsoleModel(), apps.Create, (_, _) => throw new InvalidOperationException("boom"));

        var error = Assert.Throws<InvalidOperationException>(() => host.Run(TestContext.Current.CancellationToken));

        Assert.Equal("boom", error.Message);
        Assert.Null(Assert.Single(apps.Created).Driver);
    }
}
