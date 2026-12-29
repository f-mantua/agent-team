using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Cli.Console.Views;
using AgentTeam.Cli.Console.Views.Dialogs;
using AgentTeam.Runner;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.Views;

namespace AgentTeam.Cli.Console;

/// <summary>What `team console` hands the UI: the environment and the model it starts from.</summary>
public sealed record ConsoleStart(CliEnvironment Env, ConsoleModel Model);

/// <summary>What the console reads and does besides drawing: runner files, server feeds, question texts, actions, the clock.</summary>
public sealed record ConsoleServices(RunnerWatcher Watcher, QuestionRequests Requests, ConsoleActions Actions, TimeProvider Time)
{
    /// <summary>The server source of a project's board and feed; null when there is no human token for it.</summary>
    public Func<KnownProject, ProjectFeed.ISource?> FeedSource { get; init; } = _ => null;

    /// <summary>An agent's log (project id, agent).</summary>
    public Func<string, string, AgentLog>? OpenLog { get; init; }

    public IConsoleAttacher? Attacher { get; init; }

    /// <summary>False in tests that set the runner rows themselves.</summary>
    public bool WatchRunners { get; init; } = true;

    public static ConsoleServices For(CliEnvironment env)
    {
        var credentials = new CredentialStore(env.DataDirectory);
        return new(new RunnerWatcher(env.DataDirectory, env.Time), new QuestionRequests(env), new ConsoleActions(env), env.Time)
        {
            FeedSource = project => credentials.Get(project.ProjectId, Identity.Human, project.Server) is { } token
                ? new ProjectFeed.ServerSource(env, project, token)
                : null,
            OpenLog = (projectId, agent) => new AgentLog(RunnerFiles.For(env.DataDirectory, projectId, agent, env.Time)),
            Attacher = new ConsoleAttacher(env),
        };
    }
}

/// <summary>
/// Runs the console (006 research R1): create an application → run it → dispose it, again after each hand-off. A
/// hand-off (attach) needs the whole terminal, so the application is disposed first (terminal restored, input thread
/// stopped), the child runs with the inherited terminal, then a new application starts from the same
/// <see cref="ConsoleModel"/>, so the console comes back where it was. The application is always disposed before an
/// error leaves <see cref="Run"/>, so the error is printed on a restored terminal. While an application runs, the
/// runner watcher and one feed per project update the model; moving between views rebuilds the screen in the same
/// application.
/// </summary>
public sealed class ConsoleHost(ConsoleModel model, Func<IApplication> createApplication,
    Func<IApplication, ConsoleModel, Window>? buildScreen = null, ConsoleServices? services = null)
{
    private static readonly TimeSpan BackgroundStopWait = TimeSpan.FromSeconds(2);

    private readonly HashSet<string> fetching = new(StringComparer.Ordinal); // question ids being fetched (UI thread)
    private IApplication? current;
    private ConsoleScreen? screen;
    private Action? handOff;
    private bool navigating;
    private bool askedToQuit;
    private string? statusOnReturn;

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
                    screen = null;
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
        app.Keyboard.KeyDown += (_, key) =>
        {
            if (screen is not null && !ReferenceEquals(app.TopRunnableView, screen))
            {
                return; // a dialog is open: its fields and buttons get every key (q included)
            }
            if (key == Key.Q)
            {
                key.Handled = true;
                if (model.AddAgentRunning && screen is not null)
                {
                    if (askedToQuit)
                    {
                        return; // the question is on screen, or comes after the one that is
                    }
                    askedToQuit = true;
                    screen.Ask("An add-agent run is in progress: quit anyway? (it keeps running as far as it got)", a =>
                    {
                        askedToQuit = false;
                        if (a == true)
                        {
                            app.RequestStop();
                        }
                    });
                    return;
                }
                app.RequestStop();
            }
            else if (screen is not null)
            {
                key.Handled = screen.HandleKey(key);
            }
        };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var background = StartBackground(app, stop.Token);
        try
        {
            using (ct.Register(() => app.Invoke(() => app.RequestStop())))
            {
                do
                {
                    navigating = false;
                    using var window = buildScreen?.Invoke(app, model) ?? ConsoleScreen.For(app, model, services?.Time ?? TimeProvider.System, Actions(app));
                    screen = window as ConsoleScreen;
                    if (statusOnReturn is { } text && screen is not null)
                    {
                        statusOnReturn = null;
                        screen.ShowStatus(text);
                    }
                    app.Run(window);
                    screen = null;
                }
                while (navigating && handOff is null && !ct.IsCancellationRequested);
            }
        }
        finally
        {
            stop.Cancel();
            model.Prompts.Close();
            // Background work only queues on the UI loop, so it ends promptly; it never touches a disposed app.
            Task.WaitAll(background, BackgroundStopWait);
        }
    }

    private ScreenActions Actions(IApplication app)
    {
        Task<PaletteResult> Run(string projectId, IReadOnlyList<string> args, Func<string, Task<bool>> confirm, CancellationToken ct) =>
            services is not null && model.Find(projectId) is { } project
                ? services.Actions.RunAsync(project.Known, args, confirm, ct)
                : Task.FromResult(new PaletteResult(1, "Not run: the project is not known."));
        return new()
        {
            Answer = (question, yes) => services is not null && model.Find(question.ProjectId) is { } project
                ? services.Actions.AnswerAsync(project.Known, question, yes, CancellationToken.None)
                : Task.FromResult(new ActionResult(false, "Not answered: the project is not known.")),
            Block = window => services is not null && model.Find(window.ProjectId) is { } project
                ? services.Actions.BlockAsync(project.Known, window, CancellationToken.None)
                : Task.FromResult(new ActionResult(false, "Not blocked: the project is not known.")),
            Navigate = view =>
            {
                model.View = view;
                navigating = true;
                app.RequestStop();
            },
            Attach = Attach,
            OpenLog = services?.OpenLog,
            Run = Run,
            Forget = services is null ? null : projectId =>
            {
                if (model.Find(projectId) is not { } project)
                {
                    return new ActionResult(false, "The project is not known.");
                }
                var result = services.Actions.Forget(project.Known);
                if (result.Ok)
                {
                    model.SetProjects(model.Projects.Where(p => p.Known.ProjectId != projectId).Select(p => p.Known));
                }
                return result;
            },
            Dialogs = new TerminalDialogs(app, model, Run, services?.Actions.AgentProfiles, services?.Time),
            AddAgent = services is null ? null : (request, progress) => services.Actions.AddAgentAsync(request, progress, CancellationToken.None),
        };
    }

    /// <summary>Attach (research R2): refusals and the interrupt question inside the console, then the hand-off.</summary>
    private void Attach(string projectId, string agent)
    {
        if (screen is not { } shown)
        {
            return;
        }
        if (services?.Attacher is not { } attacher || model.Find(projectId) is not { } project)
        {
            shown.ShowStatus("Attach is not available here.");
            return;
        }
        if (attacher.Refusal(project.Known, agent) is { } refusal)
        {
            shown.ShowStatus(refusal);
            return;
        }
        void Go(bool now) => HandOff(() =>
        {
            var code = attacher.Run(project.Known, agent, now);
            statusOnReturn = $"{agent}: the CLI exited with code {code}";
        });
        if (attacher.TurnRunning(project.Known, agent))
        {
            shown.Ask($"{agent} is in a turn: interrupt it? (n waits for the turn to end)", answer =>
            {
                if (answer is { } now)
                {
                    Go(now);
                }
            });
        }
        else
        {
            Go(now: false);
        }
    }

    private Task[] StartBackground(IApplication app, CancellationToken ct)
    {
        if (services is null)
        {
            return [];
        }
        var tasks = new List<Task>();
        if (services.WatchRunners)
        {
            tasks.Add(Watch(app, ct));
        }
        foreach (var project in model.Projects.Select(p => p.Known).ToList()) // UpdateSnapshot replaces list items
        {
            if (services.FeedSource(project) is not { } source)
            {
                model.UpdateSnapshot(project.ProjectId, s => s with
                {
                    State = ProjectState.Offline,
                    Error = "no human token for this project",
                });
                continue;
            }
            var feed = new ProjectFeed(project, source, services.Time, change => OnUi(app, ct, () =>
                model.UpdateSnapshot(project.ProjectId, change)));
            tasks.Add(Task.Run(() => feed.RunAsync(ct), CancellationToken.None));
        }
        return [.. tasks];
    }

    private Task Watch(IApplication app, CancellationToken ct)
    {
        IReadOnlyList<KnownProject> known = [.. model.Projects.Select(p => p.Known)];
        return Task.Run(() => services!.Watcher.RunAsync(() => Volatile.Read(ref known), result => OnUi(app, ct, () =>
        {
            model.Apply(result);
            Volatile.Write(ref known, [.. model.Projects.Select(p => p.Known)]);
            FetchRequests(app, ct);
        }), ct), CancellationToken.None);
    }

    /// <summary>Runs <paramref name="change"/> on the UI thread, then refreshes the screen; nothing once stopping.</summary>
    private void OnUi(IApplication app, CancellationToken ct, Action change)
    {
        if (ct.IsCancellationRequested)
        {
            return;
        }
        app.Invoke(() =>
        {
            if (ct.IsCancellationRequested)
            {
                return;
            }
            change();
            screen?.Refresh();
        });
    }

    /// <summary>Fetches the text of questions that have none yet, one request per id at a time.</summary>
    private void FetchRequests(IApplication app, CancellationToken ct)
    {
        foreach (var question in model.Questions.Where(q => q.Request is null && !fetching.Contains(q.QuestionId)))
        {
            if (model.Find(question.ProjectId) is not { } project)
            {
                continue;
            }
            fetching.Add(question.QuestionId);
            _ = services!.Requests.GetAsync(project.Known, question.QuestionId, ct).ContinueWith(t => OnUi(app, ct, () =>
            {
                fetching.Remove(question.QuestionId); // an offline server: tried again at a later poll
                if (t.IsCompletedSuccessfully && t.Result is { } request)
                {
                    model.SetRequest(question.QuestionId, request);
                }
            }), TaskScheduler.Default);
        }
    }
}
