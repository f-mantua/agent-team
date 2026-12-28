using System.Collections.Concurrent;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Runner;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using static AgentTeam.Cli.Tests.Console.Headless;

namespace AgentTeam.Cli.Tests.Console;

/// <summary>006 T028: attach from the console (research R2) with a fake attacher, headless.</summary>
public sealed class ConsoleAttachTests : IDisposable
{
    static readonly DateTimeOffset T0 = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);

    readonly TempDirs dirs = new();
    readonly ConsoleModel model = new();
    readonly HeadlessApps apps = new();
    readonly FakeAttacher attacher = new();
    readonly CancellationToken ct = TestContext.Current.CancellationToken;

    public ConsoleAttachTests()
    {
        model.SetProjects([new KnownProject("p1", "shop", dirs.Project, "http://127.0.0.1:5199", T0)]);
        model.UpdateSnapshot("p1", s => s with
        {
            State = ProjectState.Online,
            Runners = [Row("be-dev"), Row("fe-dev")],
        });
        model.View = new ConsoleView.Project("p1", ProjectPane.Agents);
    }

    public void Dispose() => dirs.Dispose();

    static RunnerView Row(string agent) => new("p1", agent, new RunnerStatusView(null, DisplayState.Waiting, null));

    sealed class FakeAttacher : IConsoleAttacher
    {
        public string? RefusalText { get; set; }
        public bool Running { get; set; }
        public int ExitCode { get; set; } = 3;
        public ConcurrentQueue<(string Agent, bool Now, bool ConsoleGone)> Runs { get; } = new();
        public Func<bool> ConsoleGone { get; set; } = () => false;

        public string? Refusal(KnownProject project, string agent) => RefusalText;

        public bool TurnRunning(KnownProject project, string agent) => Running;

        public int Run(KnownProject project, string agent, bool now)
        {
            Runs.Enqueue((agent, now, ConsoleGone()));
            return ExitCode;
        }
    }

    (Task<int> Run, ConsoleHost Host) Start()
    {
        var services = new ConsoleServices(
            new RunnerWatcher(dirs.DataDir), new QuestionRequests(Cli.Offline(dirs)), new ConsoleActions(Cli.Offline(dirs)), TimeProvider.System)
        {
            Attacher = attacher,
            FeedSource = _ => null,
            WatchRunners = false,
        };
        var host = new ConsoleHost(model, apps.Create, services: services);
        attacher.ConsoleGone = () => apps.Created[0].Driver is null;
        return (Task.Run(() => host.Run(ct), ct), host);
    }

    async Task<IApplication> FirstAppAsync()
    {
        var app = await Eventually(() => apps.Created.FirstOrDefault(), ct);
        await ScreenWhen(app, s => s.Contains("○ be-dev", StringComparison.Ordinal), ct);
        return app;
    }

    [Fact]
    public async Task A_disposes_the_console_runs_the_attach_then_comes_back_on_the_same_agent_with_the_exit_code()
    {
        var (run, _) = Start();
        var first = await FirstAppAsync();

        Press(first, Key.CursorDown);
        Press(first, new Key('a'));
        var second = await Eventually(() => apps.Created.Skip(1).FirstOrDefault(), ct);
        var back = await ScreenWhen(second, s => s.Contains("fe-dev: the CLI exited with code 3", StringComparison.Ordinal), ct);
        Press(second, Key.Q);

        Assert.Equal(0, await run.WaitAsync(TimeSpan.FromSeconds(10), ct));
        Assert.Equal([("fe-dev", false, true)], attacher.Runs);
        Assert.Equal(new ConsoleView.Project("p1", ProjectPane.Agents), model.View);
        Assert.Contains("2 ○ fe-dev", back, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_session_the_reason_is_shown_and_nothing_is_torn_down()
    {
        attacher.RefusalText = "'be-dev' has no session yet: send be-dev a message and let its first turn run, then attach.";
        var (run, _) = Start();
        var app = await FirstAppAsync();

        Press(app, new Key('a'));
        await ScreenWhen(app, s => s.Contains("has no session yet", StringComparison.Ordinal), ct);
        Press(app, Key.Q);

        Assert.Equal(0, await run.WaitAsync(TimeSpan.FromSeconds(10), ct));
        Assert.Empty(attacher.Runs);
        Assert.Single(apps.Created);
    }

    [Theory]
    [InlineData('y', true)]
    [InlineData('n', false)]
    public async Task During_a_turn_the_console_asks_first_whether_to_interrupt_it(char answer, bool now)
    {
        attacher.Running = true;
        var (run, _) = Start();
        var app = await FirstAppAsync();

        Press(app, new Key('a'));
        await ScreenWhen(app, s => s.Contains("interrupt it?", StringComparison.Ordinal), ct);
        Assert.Empty(attacher.Runs);
        await Task.Delay(AgentTeam.Cli.Console.Views.ConsoleScreen.ConfirmationPause + TimeSpan.FromMilliseconds(50), ct); // a new confirmation ignores y/n at first
        Press(app, new Key(answer));
        var second = await Eventually(() => apps.Created.Skip(1).FirstOrDefault(), ct);
        await ScreenWhen(second, s => s.Contains("exited with code", StringComparison.Ordinal), ct);
        Press(second, Key.Q);

        Assert.Equal(0, await run.WaitAsync(TimeSpan.FromSeconds(10), ct));
        Assert.Equal([("be-dev", now, true)], attacher.Runs);
    }

    [Fact]
    public async Task Esc_at_the_interrupt_question_cancels_the_attach()
    {
        attacher.Running = true;
        var (run, _) = Start();
        var app = await FirstAppAsync();

        Press(app, new Key('a'));
        await ScreenWhen(app, s => s.Contains("interrupt it?", StringComparison.Ordinal), ct);
        Press(app, Key.Esc);
        await ScreenWhen(app, s => !s.Contains("interrupt it?", StringComparison.Ordinal), ct);
        Press(app, Key.Q);

        Assert.Equal(0, await run.WaitAsync(TimeSpan.FromSeconds(10), ct));
        Assert.Empty(attacher.Runs);
        Assert.Equal(new ConsoleView.Project("p1", ProjectPane.Agents), model.View); // Esc answered the question only
    }
}
