using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace AgentTeam.Cli.Console.Views.Dialogs;

/// <summary>One line of a form: <paramref name="Name"/> keys the value, <paramref name="Required"/> fields may not stay blank.</summary>
public sealed record FormField(string Name, string Label, bool Required = false, string Initial = "");

/// <summary>
/// A modal form (006 T043: message, directive, task): a labelled text field per <see cref="FormField"/>, OK and Cancel.
/// Enter or OK with a required field blank keeps the dialog open and names the field; Esc or Cancel closes it with no
/// values. The values are trimmed.
/// </summary>
public sealed class FormDialog : Dialog
{
    private const int LabelWidth = 14;

    private readonly List<(FormField Field, TextField Input)> inputs = [];
    private readonly Label problem = new() { X = 0, Width = Dim.Fill() };

    private readonly Func<IReadOnlyDictionary<string, string>, string?>? validate;

    /// <param name="validate">Extra check of the whole form: a message keeps the dialog open and shows it, null accepts.</param>
    public FormDialog(string title, IReadOnlyList<FormField> fields, Func<IReadOnlyDictionary<string, string>, string?>? validate = null)
    {
        this.validate = validate;
        Title = title;
        Width = Dim.Percent(80);
        Height = fields.Count + 7;
        var y = 0;
        foreach (var field in fields)
        {
            Add(new Label { X = 0, Y = y, Text = field.Label + (field.Required ? " *" : "") + ":" });
            var input = new TextField { X = LabelWidth, Y = y, Width = Dim.Fill(), Text = field.Initial };
            inputs.Add((field, input));
            Add(input);
            y++;
        }
        problem.Y = y + 1;
        Add(problem);
        var ok = new Button { Text = "_OK", X = Pos.Center() - 10, Y = y + 3 };
        var cancel = new Button { Text = "_Cancel", X = Pos.Center() + 2, Y = y + 3 };
        ok.Accepting += (_, e) =>
        {
            e.Handled = true;
            Submit();
        };
        cancel.Accepting += (_, e) =>
        {
            e.Handled = true;
            Close();
        };
        Add(ok, cancel);
    }

    /// <summary>The trimmed values by field name once OK was accepted; null when cancelled.</summary>
    public IReadOnlyDictionary<string, string>? Values { get; private set; }

    /// <summary>Why OK was refused the last time, if it was.</summary>
    public string? Problem => problem.Text is { Length: > 0 } text ? text : null;

    public void SetValue(string name, string value) => inputs.First(i => i.Field.Name == name).Input.Text = value;

    /// <summary>Accepts the form (OK or Enter): the values, or the first missing required field named.</summary>
    public bool Submit()
    {
        var values = inputs.ToDictionary(i => i.Field.Name, i => (i.Input.Text ?? "").Trim(), StringComparer.Ordinal);
        if (inputs.FirstOrDefault(i => i.Field.Required && values[i.Field.Name].Length == 0) is { Field: { } missing })
        {
            problem.Text = $"{missing.Label} is required.";
            return false;
        }
        if (validate?.Invoke(values) is { } refused)
        {
            problem.Text = refused;
            return false;
        }
        problem.Text = "";
        Values = values;
        Close();
        return true;
    }

    protected override bool OnAccepting(CommandEventArgs args)
    {
        Submit(); // Enter in a field
        return true;
    }

    private void Close() => App?.RequestStop();
}
