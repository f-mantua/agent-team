using System.Text;
using AgentTeam.Cli.Output;

namespace AgentTeam.Cli.Console;

/// <summary>
/// 006 research R8 (FR-018, SC-006): every string from the server, logs or permission files passes here before a
/// console view shows it. The rules are <see cref="TerminalWriter"/>'s (C0/C1 controls, DEL, Unicode format characters
/// such as bidi overrides and zero-width ones, line/paragraph separators and lone surrogates become \uxxxx), a superset
/// of the characters <c>AdapterText.OneLine</c> flattens. Escaping is done here, never left to the toolkit.
/// </summary>
public static class ConsoleText
{
    /// <summary>The marker one-line views show for a line break.</summary>
    public const string LineBreak = "⏎";

    /// <summary>Multi-line text (a log, a message body): line breaks kept ("\r\n" as "\n"), the rest escaped.</summary>
    public static string Safe(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }
        var inner = new StringWriter(new StringBuilder(text.Length));
        using (var writer = new TerminalWriter(inner))
        {
            writer.Write(text);
        }
        return inner.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    /// <summary>One-line text (a title, a list row): <see cref="Safe"/>, line breaks as " ⏎ ", tabs as spaces.</summary>
    public static string SafeOneLine(string? text) =>
        Safe(text).Replace("\n", " " + LineBreak + " ", StringComparison.Ordinal).Replace('\t', ' ');
}
