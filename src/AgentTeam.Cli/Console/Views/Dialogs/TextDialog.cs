using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace AgentTeam.Cli.Console.Views.Dialogs;

/// <summary>
/// T-41: a whole message (or activity line) to read: escaped here, wrapped to the dialog, scrolled with ↑/↓, PgUp/PgDn,
/// Home/End; Enter or Esc closes it.
/// </summary>
public class TextDialog : Dialog
{
    private readonly StyledText body;
    private readonly string text;
    private List<string> rows = [];
    private int top;
    private int wrappedAt;

    /// <param name="footer">Rows left free below the text for a derived dialog.</param>
    public TextDialog(string title, string text, string hint = "↑/↓ scroll, Enter or Esc closes", int footer = 0)
    {
        this.text = ConsoleText.Safe(text);
        body = new() { X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill(footer) };
        Title = $"{ConsoleText.SafeOneLine(title)} ({hint})";
        Width = Dim.Percent(90);
        Height = Dim.Percent(80);
        Add(body);
    }

    /// <summary>True once the last row of the text has been on screen.</summary>
    protected bool EndShown { get; private set; }

    /// <summary>After the visible rows changed.</summary>
    protected virtual void OnShown()
    {
    }

    protected override void OnSubViewsLaidOut(LayoutEventArgs args)
    {
        base.OnSubViewsLaidOut(args);
        Show();
    }

    protected override bool OnKeyDown(Key key)
    {
        var page = Math.Max(1, body.Viewport.Height - 1);
        if (key == Key.Enter || key == Key.Esc)
        {
            App?.RequestStop();
            return true;
        }
        int? to = key == Key.CursorUp ? top - 1
            : key == Key.CursorDown ? top + 1
            : key == Key.PageUp ? top - page
            : key == Key.PageDown || key == Key.Space ? top + page
            : key == Key.Home ? 0
            : key == Key.End ? rows.Count
            : null;
        if (to is { } position)
        {
            top = position;
            Show();
            return true;
        }
        return base.OnKeyDown(key);
    }

    private void Show()
    {
        var (width, height) = (body.Viewport.Width, body.Viewport.Height);
        if (width <= 0 || height <= 0)
        {
            return;
        }
        if (width != wrappedAt)
        {
            rows = TextFit.Wrap(text, width);
            wrappedAt = width;
        }
        top = Math.Clamp(top, 0, Math.Max(0, rows.Count - height));
        body.Lines = [.. rows.Skip(top).Take(height).Select(r => StyledLine.Of(r))];
        EndShown |= top + height >= rows.Count;
        OnShown();
    }
}
