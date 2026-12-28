using System.Text.Json;
using AgentTeam.Cli.Runner;

namespace AgentTeam.Cli.Console.Model;

/// <summary>
/// T-41: the adapters' wording cuts each text at <see cref="AdapterText.MaxText"/> characters. This puts the whole text
/// back, with its line breaks, from the log line it came from.
/// </summary>
static class FullText
{
    /// <summary><paramref name="described"/> with every cut text replaced by the original in <paramref name="logLine"/>.</summary>
    public static string Of(string described, string logLine)
    {
        if (!described.Contains('…', StringComparison.Ordinal) || AdapterText.ParseObject(logLine) is not { } entry)
        {
            return described; // nothing was cut
        }
        var cli = entry.Str("line") is { } line && AdapterText.ParseObject(line) is { } parsed ? Texts(parsed) : [];
        List<(string Cut, string Whole)> texts = [.. Texts(entry).Concat(cli)
            .Where(t => t.Length > AdapterText.MaxText)
            .Select(t => (AdapterText.OneLine(t), t))
            .Where(t => t.Item1.EndsWith('…'))];
        var result = "";
        while (true)
        {
            var next = texts.Select(t => (At: described.IndexOf(t.Cut, StringComparison.Ordinal), t.Cut, t.Whole)).Where(t => t.At >= 0)
                .OrderBy(t => t.At).FirstOrDefault();
            if (next.Cut is null)
            {
                return result + described;
            }
            result += described[..next.At] + next.Whole;
            described = described[(next.At + next.Cut.Length)..];
        }
    }

    /// <summary>A command as it was typed: a short one is not cut, but its line breaks are spaces in <paramref name="command"/>.</summary>
    public static string Command(string command, string logLine)
    {
        if (!logLine.Contains(@"\n", StringComparison.Ordinal) || command.Contains('\n', StringComparison.Ordinal)
            || AdapterText.ParseObject(logLine)?.Str("line") is not { } line || AdapterText.ParseObject(line) is not { } parsed)
        {
            return command;
        }
        return Texts(parsed).FirstOrDefault(t => t.Contains('\n', StringComparison.Ordinal) && AdapterText.OneLine(t) == command) ?? command;
    }

    /// <summary>Every text an adapter may show: strings, the text parts of a list joined, and JSON as it is written.</summary>
    private static IEnumerable<string> Texts(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => [element.GetString()!],
        JsonValueKind.Array =>
        [
            string.Join(' ', element.EnumerateArray().Select(p => p.Str("text")).OfType<string>()),
            .. element.EnumerateArray().SelectMany(Texts),
        ],
        JsonValueKind.Object => [element.GetRawText(), .. element.EnumerateObject().SelectMany(p => Texts(p.Value))],
        _ => [],
    };
}
