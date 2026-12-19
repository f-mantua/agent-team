using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.Testing;
using Terminal.Gui.Time;
using Terminal.Gui.ViewBase;

namespace AgentTeam.Cli.Tests.Console;

/// <summary>
/// 006 T002: a Terminal.Gui application without a terminal. ANSI driver on a virtual clock, a screen of the given size,
/// keys through the input injector, the screen read back as text.
/// </summary>
public sealed class ConsoleHarness : IDisposable
{
    private ConsoleHarness(IApplication app, VirtualTimeProvider time)
    {
        App = app;
        Time = time;
    }

    public IApplication App { get; }
    public VirtualTimeProvider Time { get; }

    public static ConsoleHarness Create(int width = 80, int height = 24)
    {
        var time = new VirtualTimeProvider();
        var app = Application.Create(time);
        app.Init("ansi");
        app.Driver!.SetScreenSize(width, height);
        return new ConsoleHarness(app, time);
    }

    /// <summary>Starts <paramref name="runnable"/> without blocking; <see cref="Render"/> draws it.</summary>
    public SessionToken Begin(IRunnable runnable) => App.Begin(runnable) ?? throw new InvalidOperationException("Begin returned no session");

    /// <summary>Lays out and draws now, then returns the screen as text (one line per row).</summary>
    public string Render()
    {
        App.LayoutAndDraw(forceRedraw: true);
        return App.Driver!.ToString() ?? "";
    }

    public void Press(Key key) => App.InjectKey(key);

    public void Dispose() => App.Dispose();
}
