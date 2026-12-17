using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Cli.Console.Views;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.Views;

namespace AgentTeam.Cli.Console;

/// <summary>What `team console` hands the UI: the environment and the model it starts from.</summary>
public sealed record ConsoleStart(CliEnvironment Env, ConsoleModel Model);

/// <summary>What the console reads and does besides drawing: runner files, question texts, actions, the clock.</summary>
public sealed record ConsoleServices(RunnerWatcher Watcher, QuestionRequests Requests, ConsoleActions Actions, TimeProvider Time)
{
    public static ConsoleServices For(CliEnvironment env) =>
        new(new RunnerWatcher(env.DataDirectory, env.Time), new QuestionRequests(env), new ConsoleActions(env), env.Time);
}

/// <summary>
/// Runs the console (006 research R1): create an application → run it → dispose it, again after each hand-off. A
/// hand-off (attach) needs the whole terminal, so the application is disposed first (terminal restored, input thread
/// stopped), the child runs with the inherited terminal, then a new application starts from the same
/// <see cref="ConsoleModel"/>, so the console comes back where it was. The application is always disposed before an
/// error leaves <see cref="Run"/>, so the error is printed on a restored terminal. While an application runs, the
/// runner watcher feeds the model (T025).
/// </summary>
public sealed class ConsoleHost(ConsoleModel model, Func<IApplication> createApplication,
    Func<IApplication, ConsoleModel, Window>? buildScreen = null, ConsoleServices? services = null)
{
    private static readonly TimeSpan WatcherStopWait = TimeSpan.FromSeconds(2);

    private readonly HashSet<string> fetching = new(StringComparer.Ordinal); // question ids being fetched (UI thread)
    private IApplication? current;
    private Action? handOff;

    /// <summary>The real console: a Terminal.Gui application on this process's terminal.</summary>
    public static Task<int> RunAsync(ConsoleStart start, CancellationToken ct) =>
        Task.FromResult(new ConsoleHost(start.Model, CreateTerminalApplication, services: ConsoleServices.For(start.Env)).Run(ct));

    private static IApplication CreateTerminalApplication()
    {
        var app = Application.Create();
        app.Init();
        return app;
    }

    /// <summary>
    /// Asks to give the terminal to <paramref name="child"/> (UI thread only): the application stops and is disposed,
    /// <paramref name="child"/> runs, then the console opens again.
    /// </summary>
    public void HandOff(Action child)
    {
        handOff = child;
        current?.RequestStop();
    }

    /// <summary>Runs until q or <paramref name="ct"/>; 0 then.</summary>
    public int Run(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            handOff = null;
            using (var app = createApplication())
            {
                current = app;
                try
                {
                    RunOnce(app, ct);
                }
                finally
                {
                    current = null;
                }
            }
            if (handOff is not { } child)
            {
                break;
            }
            child();
        }
        return 0;
    }

    private void RunOnce(IApplication app, CancellationToken ct)
    {
        fetching.Clear();
        using var window = buildScreen?.Invoke(app, model) ?? Overview(app);
        var overview = window as OverviewView;
        app.Keyboard.KeyDown += (_, key) =>
        {
            if (key == Key.Q)
            {
                key.Handled = true;
                app.RequestStop();
            }
            else if (overview is not null)
            {
                key.Handled = overview.HandleKey(key);
            }
        };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var watching = Watch(app, overview, stop.Token);
        try
        {
            using (ct.Register(() => app.Invoke(() => app.RequestStop())))
            {
                app.Run(window);
            }
        }
        finally
        {
            stop.Cancel();
            // Publishing only queues work on the UI loop, so the watcher ends promptly; it never touches a disposed app.
            watching.Wait(WatcherStopWait, CancellationToken.None);
        }
    }

    private OverviewView Overview(IApplication app) =>
        new(app, model, services?.Time ?? TimeProvider.System, (question, yes) =>
            services is not null && model.Find(question.ProjectId) is { } project
                ? services.Actions.AnswerAsync(project.Known, question, yes, CancellationToken.None)
                : Task.FromResult(new ActionResult(false, "Not answered: the project is not known.")));

    private Task Watch(IApplication app, OverviewView? overview, CancellationToken ct)
    {
        if (services is null)
        {
            return Task.CompletedTask;
        }
        IReadOnlyList<KnownProject> known = [.. model.Projects.Select(p => p.Known)];
        return Task.Run(() => services.Watcher.RunAsync(() => Volatile.Read(ref known), result => app.Invoke(() =>
        {
            if (ct.IsCancellationRequested)
            {
                return;
            }
            model.Apply(result);
            Volatile.Write(ref known, [.. model.Projects.Select(p => p.Known)]);
            FetchRequests(app, overview, ct);
            overview?.Refresh();
        }), ct), CancellationToken.None);
    }

    /// <summary>Fetches the text of questions that have none yet; each arrives on the UI thread.</summary>
    private void FetchRequests(IApplication app, OverviewView? overview, CancellationToken ct)
    {
        foreach (var question in model.Questions.Where(q => q.Request is null && !fetching.Contains(q.QuestionId)))
        {
            if (model.Find(question.ProjectId) is not { } project)
            {
                continue;
            }
            fetching.Add(question.QuestionId);
            _ = services!.Requests.GetAsync(project.Known, question.QuestionId, ct).ContinueWith(t =>
            {
                if (ct.IsCancellationRequested)
                {
                    return; // the application is going away; the next one starts with an empty set
                }
                app.Invoke(() =>
                {
                    fetching.Remove(question.QuestionId); // an offline server: tried again at a later poll
                    if (t.IsCompletedSuccessfully && t.Result is { } request)
                    {
                        model.SetRequest(question.QuestionId, request);
                        overview?.Refresh();
                    }
                });
            }, TaskScheduler.Default);
        }
    }
}
