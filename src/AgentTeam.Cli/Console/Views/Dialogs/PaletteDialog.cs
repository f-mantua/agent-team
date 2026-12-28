using AgentTeam.Cli.Console.Model;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace AgentTeam.Cli.Console.Views.Dialogs;

/// <summary>How a screen runs a `team` command in a project (the host wires it to <see cref="ConsoleActions.RunAsync"/>).</summary>
public delegate Task<PaletteResult> RunCommand(string projectId, IReadOnlyList<string> args, Func<string, Task<bool>> confirm,
    CancellationToken ct);

/// <summary>
/// The command palette (006 T043, contracts/console-ui.md): a one-line input with history (↑/↓) and an output pane below
/// that also holds the results of every action. Enter runs the line in the project as human; a command that needs
/// confirmation asks it in the dialog (y/n); Esc cancels a running command, or closes the palette.
/// </summary>
public sealed class PaletteDialog : Dialog
{
    private readonly IApplication ui;
    private readonly ConsoleModel model;
    private readonly string projectId;
    private readonly RunCommand run;
    private readonly TimeProvider time;
    private readonly TextField input = new() { X = 0, Y = 0, Width = Dim.Fill() };
    private readonly Label prompt = new() { X = 0, Y = 1, Width = Dim.Fill() };
    private readonly Label output = new() { X = 0, Y = 2, Width = Dim.Fill(), Height = Dim.Fill() };
    private int historyAt;
    private TaskCompletionSource<bool>? asking;
    private DateTimeOffset askedAt;
    private CancellationTokenSource? running;

    public PaletteDialog(IApplication ui, ConsoleModel model, string projectId, string projectName, RunCommand run, TimeProvider? time = null)
    {
        this.time = time ?? TimeProvider.System;
        this.ui = ui;
        this.model = model;
        this.projectId = projectId;
        this.run = run;
        Title = $"palette · {ConsoleText.SafeOneLine(projectName)} (Enter runs, ↑/↓ history, Esc closes)";
        Width = Dim.Percent(90);
        Height = Dim.Percent(80);
        historyAt = model.PaletteHistory.Items.Count;
        Add(input, prompt, output);
        input.KeyDown += (_, key) => key.Handled = OnInputKey(key);
        input.Accepting += (_, e) =>
        {
            e.Handled = true;
            Submit();
        };
        Refresh();
    }

    /// <summary>The input text.</summary>
    public string Line
    {
        get => input.Text ?? "";
        set => input.Text = value;
    }

    /// <summary>The question being asked, if a command waits for a yes or no.</summary>
    public string? Question { get; private set; }

    public bool CommandRunning => running is not null;

    /// <summary>Runs the line in the input (Enter).</summary>
    public void Submit()
    {
        if (running is not null)
        {
            prompt.Text = "A command is running: Esc cancels it.";
            return;
        }
        var line = Line;
        Line = "";
        model.PaletteHistory.Add(line);
        historyAt = model.PaletteHistory.Items.Count;
        model.PaletteOutput.Add("> " + line.Trim());
        IReadOnlyList<string> args;
        try
        {
            args = Palette.SplitCommandLine(line);
        }
        catch (FormatException ex)
        {
            model.PaletteOutput.Add(ex.Message);
            Refresh();
            return;
        }
        var cts = running = new CancellationTokenSource();
        prompt.Text = "running… (Esc cancels)";
        var task = run(projectId, args, Confirm, cts.Token);
        task.ContinueWith(t => ui.Invoke(() => Finished(cts, t)), TaskScheduler.Default);
        Refresh();
    }

    private void Finished(CancellationTokenSource cts, Task<PaletteResult> task)
    {
        if (ReferenceEquals(running, cts))
        {
            running = null;
        }
        cts.Dispose();
        var result = task.IsCompletedSuccessfully ? task.Result : new PaletteResult(1, task.Exception?.GetBaseException().Message ?? "cancelled");
        model.PaletteOutput.Add(result.Output.Length > 0 ? result.Output : result.Ok ? "Done." : $"Failed (exit code {result.ExitCode}).");
        Refresh();
    }

    private Task<bool> Confirm(string question)
    {
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ui.Invoke(() =>
        {
            asking = answer;
            askedAt = time.GetUtcNow();
            Question = ConsoleText.SafeOneLine(question) + "  [y/n]";
            Refresh();
        });
        return answer.Task;
    }

    private bool OnInputKey(Key key)
    {
        if (asking is { } answer)
        {
            // As on the screens: a y or n typed before the question was read decides nothing.
            var read = time.GetUtcNow() - askedAt >= ConsoleScreen.ConfirmationPause;
            if (key == Key.Esc || (read && (key == Key.Y || key == Key.N)))
            {
                asking = null;
                Question = null;
                answer.TrySetResult(key == Key.Y);
                Refresh();
            }
            return true;
        }
        if (key == Key.Esc && running is { } cts)
        {
            cts.Cancel();
            return true;
        }
        if (key == Key.CursorUp || key == Key.CursorDown)
        {
            var items = model.PaletteHistory.Items;
            historyAt = Math.Clamp(historyAt + (key == Key.CursorUp ? -1 : 1), 0, items.Count);
            Line = historyAt < items.Count ? items[historyAt] : "";
            return true;
        }
        return false;
    }

    private void Refresh()
    {
        prompt.Text = Question ?? (running is not null ? "running… (Esc cancels)" : "");
        var lines = model.PaletteOutput.Lines;
        var height = Math.Max(5, output.Viewport.Height);
        output.Text = string.Join('\n', lines.Skip(Math.Max(0, lines.Count - height)));
        SetNeedsDraw();
    }
}
