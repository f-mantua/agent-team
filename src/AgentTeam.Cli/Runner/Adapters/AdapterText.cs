using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentTeam.Cli.Runner;

/// <summary>Helpers shared by the adapters: versions, JSON lines, one-line text, common checks.</summary>
static partial class AdapterText
{
    /// <summary>Longest text shown by <c>Describe</c> (contracts/adapters.md: first 200 characters).</summary>
    public const int MaxText = 200;

    static readonly string[] AuthMarkers =
        ["Invalid API key", "Please run /login", "authentication_error", "\"error\":\"authentication_failed\""];

    [GeneratedRegex(@"(\d+)\.(\d+)\.(\d+)")]
    private static partial Regex VersionPattern();

    public static Version? ParseVersion(string output)
    {
        var m = VersionPattern().Match(output);
        if (!m.Success)
            return null;
        int Part(int i) => int.Parse(m.Groups[i].ValueSpan, CultureInfo.InvariantCulture);
        return new Version(Part(1), Part(2), Part(3));
    }

    /// <summary>The line as a JSON object, or null when it is not one (blank, plain text, array).</summary>
    public static JsonElement? ParseObject(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(line);
            return doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string? Str(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    public static JsonElement? Prop(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v : null;

    /// <summary>Whitespace collapsed to single spaces, cut at <see cref="MaxText"/> characters with an ellipsis.</summary>
    public static string OneLine(string text)
    {
        var flat = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return flat.Length <= MaxText ? flat : string.Concat(flat.AsSpan(0, MaxText), "…");
    }

    /// <summary>The most telling argument of a tool call: a command, a path, a pattern; else the compact JSON.</summary>
    public static string ToolArgument(JsonElement? input)
    {
        if (input is not { } i)
            return "";
        foreach (var key in (string[])["command", "file_path", "path", "fileName", "pattern", "url", "query"])
        {
            if (i.Str(key) is { Length: > 0 } s)
                return OneLine(s);
        }
        return OneLine(i.GetRawText());
    }

    public static bool IsAuthFailure(IEnumerable<string> lines) =>
        lines.Any(l => AuthMarkers.Any(m => l.Contains(m, StringComparison.Ordinal)));

    /// <summary>`exit N` plus the last non-blank stderr line, for a turn that ended without a result.</summary>
    public static string NoResult(IReadOnlyList<string> stderr, int exitCode)
    {
        var last = stderr.LastOrDefault(l => !string.IsNullOrWhiteSpace(l));
        var exit = exitCode.ToString(CultureInfo.InvariantCulture);
        return last is null ? $"exit {exit} without a result" : $"exit {exit} without a result: {OneLine(last)}";
    }

    /// <summary>Errors common to every CLI: `trusted` needs `acceptRisk`, rules cannot be blank.</summary>
    public static List<(string Field, string Message)> CommonErrors(AgentSpec agent)
    {
        var errors = new List<(string, string)>();
        if (agent.Permissions == PermissionProfile.Trusted && !agent.AcceptRisk)
            errors.Add(("acceptRisk", "the trusted profile requires acceptRisk: true"));
        for (var j = 0; j < agent.Allow.Count; j++)
        {
            if (string.IsNullOrWhiteSpace(agent.Allow[j]))
                errors.Add(($"allow[{j.ToString(CultureInfo.InvariantCulture)}]", "a rule cannot be empty"));
        }
        for (var j = 0; j < agent.Deny.Count; j++)
        {
            if (string.IsNullOrWhiteSpace(agent.Deny[j]))
                errors.Add(($"deny[{j.ToString(CultureInfo.InvariantCulture)}]", "a rule cannot be empty"));
        }
        return errors;
    }

    /// <summary>Refuses to build a `trusted` invocation without `acceptRisk` (it would bypass every permission).</summary>
    public static void EnsureRiskAccepted(AgentSpec agent)
    {
        if (agent.Permissions == PermissionProfile.Trusted && !agent.AcceptRisk)
            throw new InvalidOperationException($"Agent '{agent.Name}': the trusted profile requires acceptRisk: true.");
    }

    public static string Plural(long n, string one) =>
        $"{n.ToString(CultureInfo.InvariantCulture)} {one}{(n == 1 ? "" : "s")}";
}
