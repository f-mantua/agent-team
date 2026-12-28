using System.Globalization;
using System.Text;
using Terminal.Gui.Drawing;
using Terminal.Gui.Text;
using Terminal.Gui.ViewBase;
using Attribute = Terminal.Gui.Drawing.Attribute;

namespace AgentTeam.Cli.Console.Views;

/// <summary>The few colours the console uses; <see cref="Normal"/> is the terminal's own.</summary>
public enum Tone
{
    Normal,
    Bold,
    Dim,
    Grey,
    Green,
    Yellow,
    Red,
}

/// <summary>Text of one tone. Already escaped (<see cref="ConsoleText"/>): the view draws it as it is.</summary>
public readonly record struct TextRun(string Text, Tone Tone = Tone.Normal);

/// <summary>One screen row made of <see cref="TextRun"/>s.</summary>
public sealed class StyledLine
{
    private readonly List<TextRun> runs = [];

    public IReadOnlyList<TextRun> Runs => runs;

    public int Width { get; private set; }

    public static StyledLine Of(string text, Tone tone = Tone.Normal) => new StyledLine().Add(text, tone);

    public StyledLine Add(string text, Tone tone = Tone.Normal)
    {
        if (text.Length > 0)
        {
            runs.Add(new(text, tone));
            Width += text.GetColumns();
        }
        return this;
    }

    public StyledLine Add(StyledLine other)
    {
        foreach (var run in other.Runs)
        {
            Add(run.Text, run.Tone);
        }
        return this;
    }

    /// <summary>Adds <paramref name="text"/> cut with "…" so that the line is at most <paramref name="width"/> columns.</summary>
    public StyledLine AddFit(string text, int width, Tone tone = Tone.Normal) => Add(TextFit.Fit(text, width - Width), tone);

    /// <summary>Spaces up to <paramref name="width"/> columns.</summary>
    public StyledLine PadTo(int width) => Add(new string(' ', Math.Max(0, width - Width)));
}

/// <summary>Cutting and wrapping by terminal columns (wide characters take two), never inside a character.</summary>
public static class TextFit
{
    /// <summary><paramref name="text"/> in at most <paramref name="width"/> columns, "…" at the end when cut.</summary>
    public static string Fit(string text, int width)
    {
        if (width <= 0)
        {
            return "";
        }
        var used = 0;
        var cut = 0; // where the text ends if the ellipsis is needed
        var elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            var columns = elements.GetTextElement().GetColumns();
            if (used + columns > width)
            {
                return text[..cut] + "…";
            }
            used += columns;
            if (used <= width - 1)
            {
                cut = elements.ElementIndex + elements.GetTextElement().Length;
            }
        }
        return text;
    }

    /// <summary><see cref="Fit"/>, then spaces up to exactly <paramref name="width"/> columns.</summary>
    public static string Cell(string text, int width)
    {
        var fit = Fit(text, width);
        return fit + new string(' ', Math.Max(0, width - fit.GetColumns()));
    }

    /// <summary>
    /// Rows of at most <paramref name="width"/> columns, broken at a space when there is one, at line breaks always; with
    /// <paramref name="max"/> the last row says "…" when there was more.
    /// </summary>
    public static List<string> Wrap(string text, int width, int max = int.MaxValue)
    {
        var rows = new List<string>();
        width = Math.Max(2, width); // a wide character always fits
        foreach (var line in text.Split('\n'))
        {
            var row = new StringBuilder();
            var used = 0;
            var elements = StringInfo.GetTextElementEnumerator(line);
            while (elements.MoveNext())
            {
                var element = elements.GetTextElement();
                var columns = element.GetColumns();
                if (used + columns > width)
                {
                    if (rows.Count + 1 == max)
                    {
                        rows.Add(Fit(row.ToString() + element, width));
                        return rows;
                    }
                    var full = row.ToString();
                    var space = element == " " ? full.Length : full.LastIndexOf(' ');
                    var rest = space > 0 && space < full.Length ? full[(space + 1)..] : "";
                    rows.Add(space > 0 ? full[..space] : full);
                    row.Clear().Append(rest);
                    used = rest.GetColumns();
                    if (element == " ")
                    {
                        continue;
                    }
                }
                row.Append(element);
                used += columns;
            }
            if (rows.Count == max)
            {
                rows[^1] = Fit(rows[^1] + " …", width);
                return rows;
            }
            rows.Add(row.ToString());
        }
        return rows;
    }
}

/// <summary>Draws <see cref="StyledLine"/>s, one per row, no wrapping, no hot keys (an underscore is an underscore).</summary>
public sealed class StyledText : View
{
    private IReadOnlyList<StyledLine> lines = [];

    public StyledText() => CanFocus = false;

    public IReadOnlyList<StyledLine> Lines
    {
        get => lines;
        set
        {
            lines = value;
            SetNeedsDraw();
        }
    }

    protected override bool OnDrawingContent(DrawContext? context)
    {
        var normal = GetAttributeForRole(VisualRole.Normal);
        for (var y = 0; y < Math.Min(lines.Count, Viewport.Height); y++)
        {
            Move(0, y);
            foreach (var run in lines[y].Runs)
            {
                SetAttribute(Paint(run.Tone, normal));
                AddStr(run.Text);
            }
        }
        SetAttribute(normal);
        return true;
    }

    private static Attribute Paint(Tone tone, Attribute normal) => tone switch
    {
        Tone.Bold => new(normal.Foreground, normal.Background, TextStyle.Bold),
        Tone.Dim => new(ColorName16.DarkGray, normal.Background),
        Tone.Grey => new(ColorName16.Gray, normal.Background),
        Tone.Green => new(ColorName16.Green, normal.Background),
        Tone.Yellow => new(ColorName16.BrightYellow, normal.Background),
        Tone.Red => new(ColorName16.BrightRed, normal.Background),
        _ => normal,
    };
}
