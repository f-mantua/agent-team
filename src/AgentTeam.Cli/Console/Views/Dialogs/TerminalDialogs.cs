using AgentTeam.Cli.Console.Model;
using Terminal.Gui.App;

namespace AgentTeam.Cli.Console.Views.Dialogs;

/// <summary>The modal dialogs a screen can open; tests script them.</summary>
public interface IConsoleDialogs
{
    /// <summary>Shows a form and waits: the trimmed values by field name, or null when cancelled.</summary>
    IReadOnlyDictionary<string, string>? Ask(string title, IReadOnlyList<FormField> fields);

    /// <summary>Opens the command palette for a project and waits until it is closed.</summary>
    void Palette(string projectId);
}

/// <summary>The real dialogs: each one runs modally in the console's application, on the UI thread.</summary>
public sealed class TerminalDialogs(IApplication app, ConsoleModel model, RunCommand run) : IConsoleDialogs
{
    public IReadOnlyDictionary<string, string>? Ask(string title, IReadOnlyList<FormField> fields)
    {
        using var form = new FormDialog(title, fields);
        app.Run(form);
        return form.Values;
    }

    public void Palette(string projectId)
    {
        if (model.Find(projectId) is not { } project)
        {
            return;
        }
        using var palette = new PaletteDialog(app, model, projectId, project.Known.Name, run);
        app.Run(palette);
    }
}
