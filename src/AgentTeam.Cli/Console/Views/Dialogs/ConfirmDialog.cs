using AgentTeam.Cli.Console.Profiles;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace AgentTeam.Cli.Console.Views.Dialogs;

/// <summary>
/// The confirmation before an agent is added (FR-015, contracts/profiles.md): everything the new agent will get, and for
/// `edits`/`trusted` an explicit "I grant these permissions" box that must be ticked. Esc or Cancel confirms nothing.
/// </summary>
public sealed class ConfirmDialog : Dialog
{
    public const string GrantText = "I grant these permissions";

    private readonly CheckBox? grant;
    private readonly Label problem = new() { X = 0, Width = Dim.Fill() };

    public ConfirmDialog(string title, string summary, bool needsGrant)
    {
        Title = title;
        Width = Dim.Percent(90);
        var lines = summary.Split('\n').Length;
        Height = lines + (needsGrant ? 8 : 6);
        Add(new Label { X = 0, Y = 0, Text = summary });
        var y = lines + 1;
        if (needsGrant)
        {
            grant = new CheckBox { X = 0, Y = y, Text = GrantText };
            Add(grant);
            y++;
        }
        problem.Y = y;
        Add(problem);
        var ok = new Button { Text = "_OK", X = Pos.Center() - 10, Y = y + 2 };
        var cancel = new Button { Text = "_Cancel", X = Pos.Center() + 2, Y = y + 2 };
        ok.Accepting += (_, e) =>
        {
            e.Handled = true;
            Confirm();
        };
        cancel.Accepting += (_, e) =>
        {
            e.Handled = true;
            App?.RequestStop();
        };
        Add(ok, cancel);
    }

    /// <summary>True once OK was accepted (with the box ticked when it is there).</summary>
    public bool Confirmed { get; private set; }

    public string? Problem => problem.Text is { Length: > 0 } text ? text : null;

    public void Tick() => grant!.Value = CheckState.Checked;

    /// <summary>OK: refused with a message while a needed grant is not ticked.</summary>
    public bool Confirm()
    {
        if (grant is not null && grant.Value != CheckState.Checked)
        {
            problem.Text = $"Tick \"{GrantText}\" to continue.";
            return false;
        }
        Confirmed = true;
        App?.RequestStop();
        return true;
    }

    protected override bool OnAccepting(CommandEventArgs args)
    {
        Confirm();
        return true;
    }
}
