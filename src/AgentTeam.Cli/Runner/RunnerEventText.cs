using System.Globalization;
using System.Text.Json.Nodes;

namespace AgentTeam.Cli.Runner;

/// <summary>
/// One runner log line as readable text, `HH:mm:ss  &lt;what happened&gt;` in local time (T-17: extracted from
/// LogsCommand). CLI output lines go through <c>describeCliLine</c> (the adapter's Describe) when given.
/// </summary>
public static class RunnerEventText
{
    /// <summary>Harmless notices a CLI prints on every turn: hidden from the readable view, kept by --raw.</summary>
    private static readonly string[] Notices =
    [
        // Copilot, when the agent's folder is not a trusted folder (T082).
        "Skipped workspace MCP servers",
    ];

    /// <summary>The line with its time; null when it is not JSON or there is nothing to show for it.</summary>
    public static string? Format(string line, Func<string, string?>? describeCliLine)
    {
        if (RunnerLog.Parse(line) is not { } entry || Describe(entry, describeCliLine) is not { } text)
        {
            return null;
        }
        var at = DateTimeOffset.TryParse((string?)entry["ts"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var ts)
            ? ts.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture)
            : "--:--:--";
        return $"{at}  {text}";
    }

    /// <summary>What a log entry says, on one line; null for entries that are not shown.</summary>
    public static string? Describe(JsonObject entry, Func<string, string?>? describeCliLine)
    {
        switch ((string?)entry["kind"])
        {
            case "cli":
                return entry["line"] is JsonValue v && v.TryGetValue<string>(out var cliLine) && !IsNotice(cliLine)
                    ? describeCliLine is null ? AdapterText.OneLine(cliLine) : describeCliLine(cliLine)
                    : null;
            case "cli_err":
                return entry["line"] is JsonValue e && e.TryGetValue<string>(out var errLine) && !string.IsNullOrWhiteSpace(errLine)
                    && !IsNotice(errLine)
                    ? $"stderr: {AdapterText.OneLine(errLine)}"
                    : null;
            case "runner":
                return DescribeEvent(entry);
            default:
                return null;
        }
    }

    private static bool IsNotice(string line) => Notices.Any(n => line.Contains(n, StringComparison.Ordinal));

    private static string DescribeEvent(JsonObject entry)
    {
        var name = AdapterText.OneLine(entry["event"] is JsonValue ev && ev.TryGetValue<string>(out var n) ? n : "event");
        switch (name)
        {
            case "turn_start":
                var messages = entry["messages"] is JsonArray m ? m.Count : 0;
                return $"turn {Text(entry["turn"])} started ({messages.ToString(CultureInfo.InvariantCulture)} message{(messages == 1 ? "" : "s")})";
            case "turn_end":
                var seconds = entry["durationMs"] is JsonValue d && d.TryGetValue<long>(out var ms)
                    ? $", {(ms / 1000.0).ToString("0.0", CultureInfo.InvariantCulture)} s"
                    : "";
                return $"turn {Text(entry["turn"])} ended: {Text(entry["outcome"])}, exit {Text(entry["exitCode"])}{seconds}";
            default:
                var fields = entry.Where(p => p.Key is not ("ts" or "kind" or "event")).Select(p => $"{AdapterText.OneLine(p.Key)}={Text(p.Value)}");
                return string.Join(' ', new[] { name }.Concat(fields));
        }
    }

    private static string Text(JsonNode? node) => node switch
    {
        null => "?",
        JsonValue v when v.TryGetValue<string>(out var s) => AdapterText.OneLine(s),
        _ => AdapterText.OneLine(node.ToJsonString()),
    };
}
