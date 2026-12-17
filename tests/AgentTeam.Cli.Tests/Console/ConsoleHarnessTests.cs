using Terminal.Gui.Input;
using Terminal.Gui.Views;

namespace AgentTeam.Cli.Tests.Console;

/// <summary>006 T002: the headless harness the console view tests use.</summary>
public class ConsoleHarnessTests
{
    [Fact]
    public void A_window_with_a_label_renders_its_text()
    {
        using var h = ConsoleHarness.Create(40, 10);
        using var window = new Window();
        window.Add(new Label { Text = "hello" });
        var session = h.Begin(window);

        var screen = h.Render();

        Assert.Contains("hello", screen, StringComparison.Ordinal);
        h.App.End(session);
    }

    [Fact]
    public async Task An_application_level_q_ends_the_run_loop()
    {
        // Research R1: global keys are bound at application level (a list's type-ahead would eat letters).
        using var h = ConsoleHarness.Create(40, 10);
        using var window = new Window();
        window.Add(new Label { Text = "hello" });
        h.App.Keyboard.KeyDown += (_, key) =>
        {
            if (key == Key.Q)
            {
                h.App.RequestStop();
                key.Handled = true;
            }
        };
        h.App.AddTimeout(TimeSpan.Zero, () =>
        {
            h.Press(Key.Q);
            return false;
        });

        var run = Task.Run(() => h.App.Run(window));

        await run.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }
}
