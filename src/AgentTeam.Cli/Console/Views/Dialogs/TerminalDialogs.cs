using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Cli.Console.Profiles;
using Terminal.Gui.App;

namespace AgentTeam.Cli.Console.Views.Dialogs;

/// <summary>The modal dialogs a screen can open; tests script them.</summary>
public interface IConsoleDialogs
{
    /// <summary>Shows a form and waits: the trimmed values by field name, or null when cancelled.</summary>
    IReadOnlyDictionary<string, string>? Ask(string title, IReadOnlyList<FormField> fields);

    /// <summary>Opens the command palette for a project and waits until it is closed.</summary>
    void Palette(string projectId);

    /// <summary>Shows a whole text (a message, an activity line) until it is closed.</summary>
    void ShowText(string title, string text);

    /// <summary>Shows a whole permission request: yes, no, or null when it was closed without an answer.</summary>
    bool? ShowRequest(string title, string request);

    /// <summary>Picks a profile, a name, a folder and a base ref, then asks the confirmation (FR-015); null when cancelled.</summary>
    AddAgentRequest? AskAddAgent(KnownProject project);

    /// <summary>Lists, adds and removes custom profiles until closed; what was done last, or null.</summary>
    string? ManageProfiles();
}

/// <summary>The real dialogs: each one runs modally in the console's application, on the UI thread.</summary>
public sealed class TerminalDialogs(IApplication app, ConsoleModel model, RunCommand run, ProfileStore? profiles = null,
    TimeProvider? time = null) : IConsoleDialogs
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
        using var palette = new PaletteDialog(app, model, projectId, project.Known.Name, run, time);
        app.Run(palette);
    }

    public void ShowText(string title, string text)
    {
        using var dialog = new TextDialog(title, text);
        app.Run(dialog);
    }

    public bool? ShowRequest(string title, string request)
    {
        using var dialog = new RequestDialog(title, request, time ?? TimeProvider.System);
        app.Run(dialog);
        return dialog.Answer;
    }

    public AddAgentRequest? AskAddAgent(KnownProject project)
    {
        if (profiles is null)
        {
            return null;
        }
        var list = profiles.List();
        var names = string.Join(", ", list.Profiles.Select(p => p.Name));
        var title = $"Add an agent · profiles: {names}" + (list.Error is null ? "" : " (custom profiles not offered: see profiles.json)");
        AgentProfile? chosen = null;
        using var form = new FormDialog(title,
        [
            new FormField("profile", "Profile", Required: true, Initial: list.Profiles[0].Name),
            new FormField("name", "Agent name", Required: true),
            new FormField("folder", "Folder"),
            new FormField("base", "Base ref", Initial: "HEAD"),
        ], values =>
        {
            chosen = list.Profiles.FirstOrDefault(p => p.Name == values["profile"]);
            if (chosen is null)
            {
                return $"No profile named {values["profile"]}.";
            }
            return Core.Domain.Names.IsValidAgentSegment(values["name"]) ? null : "Agent name: 1-63 lowercase letters, digits or '-'.";
        });
        app.Run(form);
        if (form.Values is not { } v || chosen is null)
        {
            return null;
        }
        var folder = v["folder"].Length > 0 ? Path.GetFullPath(v["folder"], project.Folder) : ProfileForms.DefaultFolder(project.Folder, v["name"]);
        var baseRef = v["base"].Length > 0 ? v["base"] : "HEAD";
        using var confirm = new ConfirmDialog("Confirm: add agent", ProfileForms.Summary(chosen, v["name"], folder, baseRef), chosen.NeedsGrant);
        app.Run(confirm);
        return confirm.Confirmed ? new AddAgentRequest(project, chosen, v["name"], folder, baseRef) : null;
    }

    public string? ManageProfiles()
    {
        if (profiles is null)
        {
            return null;
        }
        string? last = null;
        while (true)
        {
            var list = profiles.List();
            var custom = list.Profiles.Where(p => !p.BuiltIn).Select(p => p.Name).ToList();
            var title = $"Profiles · built-in: {string.Join(", ", list.Profiles.Where(p => p.BuiltIn).Select(p => p.Name))} · custom: "
                + (custom.Count == 0 ? "none" : string.Join(", ", custom)) + " · action add or delete, Esc closes";
            using var menu = new FormDialog(title, [new FormField("action", "Action", Required: true, Initial: "add"), new FormField("name", "Delete name")],
                v => v["action"] is "add" or "delete" ? null : "Action is add or delete.");
            app.Run(menu);
            if (menu.Values is not { } chosen)
            {
                return last;
            }
            if (chosen["action"] == "delete")
            {
                last = profiles.Delete(chosen["name"]) ? $"Deleted profile {chosen["name"]}." : $"No custom profile named {chosen["name"]}.";
                continue;
            }
            AgentProfile? made = null;
            using var form = new FormDialog("New custom profile", ProfileForms.CustomFields, values =>
            {
                var (profile, error) = ProfileForms.FromForm(values);
                made = profile;
                return error ?? profiles.Save(profile!).FirstOrDefault();
            });
            app.Run(form);
            if (form.Values is not null && made is not null)
            {
                last = $"Saved profile {made.Name}.";
            }
        }
    }
}
