using System.Globalization;
using System.Text;

namespace AgentTeam.Cli.Output;

/// <summary>
/// HOTFIX-005: everything the CLI writes for a person passes here. Agents write message bodies, titles, logs: an escape
/// sequence must not drive the human's terminal, and a bidi override must not disguise text. Control characters (C0, C1)
/// except newline, tab and "\r\n", Unicode format characters (bidi, zero-width), line/paragraph separators and lone
/// surrogates are written as \uxxxx, the rules of PermitDecision.Quote. Inside a JSON string that means the same
/// character, so --json output stays valid and unchanged in meaning.
/// </summary>
public sealed class TerminalWriter(TextWriter inner) : TextWriter
{
    char? held;

    public override Encoding Encoding => inner.Encoding;

    public override IFormatProvider FormatProvider => inner.FormatProvider;

    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string NewLine
    {
        get => inner.NewLine;
        set => inner.NewLine = value;
    }

    /// <summary>True for a character written as \uxxxx (a surrogate is judged on its own: pairs are handled by the writer).</summary>
    public static bool MustEscape(char c) =>
        (char.IsControl(c) && c is not '\n' and not '\t')
        || char.GetUnicodeCategory(c) is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;

    /// <summary>
    /// A character outside the BMP that must be shown as escapes (PR #15 review 1): format characters such as the Unicode
    /// tags U+E0001 and U+E0020..U+E007F, which hide ASCII text. Judged as one Rune, not as two surrogates.
    /// </summary>
    public static bool IsInvisible(Rune rune) =>
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.Format or UnicodeCategory.Control
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;

    /// <summary>Only fixed colour controls go directly to the terminal. The label is escaped normally.</summary>
    internal void WriteAttention(string label)
    {
        inner.Write("\u001b[33m");
        try { Write(label); }
        finally { inner.Write("\u001b[0m"); }
    }

    public override void Write(char value)
    {
        if (held is { } h)
        {
            held = null;
            if (h == '\r' && value == '\n')
            {
                inner.Write("\r\n");
                return;
            }
            if (char.IsHighSurrogate(h) && char.IsLowSurrogate(value))
            {
                if (IsInvisible(new Rune(h, value)))
                {
                    Escape(h);
                    Escape(value);
                }
                else
                {
                    inner.Write(h);
                    inner.Write(value);
                }
                return;
            }
            Escape(h);
        }
        if (value == '\r' || char.IsHighSurrogate(value))
        {
            held = value;
        }
        else if (char.IsLowSurrogate(value) || MustEscape(value))
        {
            Escape(value);
        }
        else
        {
            inner.Write(value);
        }
    }

    public override void Write(string? value)
    {
        if (value is null)
            return;
        foreach (var c in value)
            Write(c);
    }

    public override void Write(char[] buffer, int index, int count)
    {
        for (var i = index; i < index + count; i++)
            Write(buffer[i]);
    }

    public override Task WriteAsync(char value)
    {
        Write(value);
        return Task.CompletedTask;
    }

    public override Task WriteAsync(string? value)
    {
        Write(value);
        return Task.CompletedTask;
    }

    public override Task WriteAsync(char[] buffer, int index, int count)
    {
        Write(buffer, index, count);
        return Task.CompletedTask;
    }

    public override Task WriteLineAsync(string? value)
    {
        WriteLine(value);
        return Task.CompletedTask;
    }

    public override Task WriteLineAsync()
    {
        WriteLine();
        return Task.CompletedTask;
    }

    public override void Flush()
    {
        if (held is { } h)
        {
            held = null;
            Escape(h);
        }
        inner.Flush();
    }

    public override async Task FlushAsync()
    {
        Flush();
        await inner.FlushAsync();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Flush();
        }
        // The inner writer belongs to the caller (the console or a test's StringWriter).
        base.Dispose(disposing);
    }

    void Escape(char c) => inner.Write("\\u" + ((int)c).ToString("x4", CultureInfo.InvariantCulture));
}
