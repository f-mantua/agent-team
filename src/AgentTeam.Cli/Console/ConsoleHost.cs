using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console.Model;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace AgentTeam.Cli.Console;

/// <summary>What `team console` hands the UI: the environment and the model it starts from.</summary>
public sealed record ConsoleStart(CliEnvironment Env, ConsoleModel Model);

/// <summary>
/// Runs the console (006 research R1): create an application → run it → dispose it, again after each hand-off. A
/// hand-off (attach) needs the whole terminal, so the application is disposed first (terminal restored, input thread
/// stopped), the child runs with the inherited terminal, then a new application starts from the same
/// <see cref="ConsoleModel"/>, so the console comes back where it was. The application is always disposed before an
/// error leaves <see cref="Run"/>, so the error is printed on a restored terminal.
/// </summary>
public sealed class ConsoleHost(ConsoleModel model, Func<IApplication> createApplication,
    Func<IApplication, ConsoleModel, Window>? buildScreen = null)
{
    private readonly Func<IApplication, ConsoleModel, Window> screen = buildScreen ?? OverviewScreen.Build;
    private IApplication? current;
    private Action? handOff;

    /// <summary>The real console: a Terminal.Gui application on this process's terminal.</summary>
    public static Task<int> RunAsync(ConsoleStart start, CancellationToken ct) =>
        Task.FromResult(new ConsoleHost(start.Model, CreateTerminalApplication).Run(ct));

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
                    using var window = screen(app, model);
                    app.Keyboard.KeyDown += (_, key) =>
                    {
                        if (key == Key.Q)
                        {
                            key.Handled = true;
                            app.RequestStop();
                        }
                    };
                    using (ct.Register(() => app.Invoke(() => app.RequestStop())))
                    {
                        app.Run(window);
                    }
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
}

/// <summary>The all-projects overview (T015 skeleton: the known projects, or how to add one).</summary>
internal static class OverviewScreen
{
    public const string NoProjects = "No projects yet.";

    public static Window Build(IApplication app, ConsoleModel model)
    {
        var window = new Window { Title = "team console" };
        var lines = model.Projects.Count == 0
            ? [NoProjects, KnownProjects.NothingFoundHint]
            : model.Projects.Select(p => $"{ConsoleText.SafeOneLine(p.Known.Name)}  {p.Snapshot.State.ToString().ToLowerInvariant()}").ToList();
        window.Add(new Label { Text = string.Join('\n', lines) });
        window.Add(new Label { Text = "q quit", Y = Pos.AnchorEnd(1) });
        return window;
    }
}
