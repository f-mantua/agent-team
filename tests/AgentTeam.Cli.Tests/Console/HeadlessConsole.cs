using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.Testing;
using Terminal.Gui.Time;

namespace AgentTeam.Cli.Tests.Console;

/// <summary>
/// Headless applications for <see cref="AgentTeam.Cli.Console.ConsoleHost"/> tests: each one is an ANSI-driver app on
/// a virtual clock; once running it runs <paramref name="onRunning"/> on its UI thread.
/// </summary>
public sealed class HeadlessApps(Action<IApplication>? onRunning = null, int width = 100, int height = 30)
{
    private readonly Lock gate = new();
    private readonly List<IApplication> created = [];

    public IReadOnlyList<IApplication> Created
    {
        get
        {
            lock (gate)
            {
                return [.. created];
            }
        }
    }

    public IApplication Create()
    {
        var app = Application.Create(new VirtualTimeProvider());
        app.Init("ansi");
        app.Driver!.SetScreenSize(width, height);
        if (onRunning is not null)
        {
            app.AddTimeout(TimeSpan.Zero, () =>
            {
                onRunning(app);
                return false;
            });
        }
        lock (gate)
        {
            created.Add(app);
        }
        return app;
    }
}

/// <summary>Driving a running headless console from the test thread.</summary>
public static class Headless
{
    /// <summary>Lays out and draws now (UI thread), then the screen as text.</summary>
    public static string Screen(IApplication app)
    {
        app.LayoutAndDraw(forceRedraw: true);
        return app.Driver!.ToString() ?? "";
    }

    public static async Task<T> Eventually<T>(Func<T?> get, CancellationToken ct) where T : class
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
    public static async Task<string> ScreenWhen(IApplication app, Func<string, bool> condition, CancellationToken ct)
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

    /// <summary>A key, as typed, on the UI thread.</summary>
    public static void Press(IApplication app, Key key) => app.Invoke(() => app.InjectKey(key));
}
