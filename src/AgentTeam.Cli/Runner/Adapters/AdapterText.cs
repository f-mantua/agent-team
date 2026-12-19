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

    /// <summary><see cref="Flatten"/>, cut at <see cref="MaxText"/> characters with an ellipsis.</summary>
    public static string OneLine(string text)
    {
        var flat = Flatten(text);
        return flat.Length <= MaxText ? flat : string.Concat(flat.AsSpan(0, MaxText), "…");
    }

    /// <summary>
    /// Text safe to show a person on one line: control characters (line breaks, ESC, NUL, …) and Unicode format
    /// characters (bidi overrides, zero-width) become spaces, whitespace collapses to single spaces.
    /// </summary>
    public static string Flatten(string text)
    {
        var cleaned = string.Create(text.Length, text, static (span, source) =>
        {
            for (var i = 0; i < source.Length; i++)
            {
                var c = source[i];
                span[i] = char.IsControl(c) || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format ? ' ' : c;
            }
        });
        return string.Join(' ', cleaned.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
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

    /// <summary>
    /// T-21: the CLI refused to create <paramref name="sessionId"/> because it already exists (claude: "Session ID &lt;id&gt; is
    /// already in use"). Only the CLI's own startup diagnostic for our session counts, not any text that holds the id and
    /// the words "already in use" (a JSON result line carries session_id; a port can be in use too).
    /// </summary>
    public static bool IsSessionInUse(IEnumerable<string> lines, string sessionId) =>
        Diagnostic(lines, $"Session ID {Regex.Escape(sessionId)} is already in use\\.?");

    /// <summary>
    /// T-21: the CLI cannot resume <paramref name="sessionId"/> because it does not exist (claude: "No conversation found
    /// with session ID: &lt;id&gt;"). Only that diagnostic naming our own session counts.
    /// </summary>
    public static bool IsSessionMissing(IEnumerable<string> lines, string sessionId) =>
        Diagnostic(lines, $"No conversation found with session ID: {Regex.Escape(sessionId)}\\.?");

    /// <summary>
    /// A whole line that is the diagnostic (optionally after "Error:"), as the CLI prints it on stderr. The caller passes
    /// stderr lines only; text that merely contains the words (a quoted line in a result, a log) does not match.
    /// <paramref name="pattern"/> has its literal parts regex-escaped except what the caller wrote as a regex (`\.?`).
    /// </summary>
    private static bool Diagnostic(IEnumerable<string> lines, string pattern)
    {
        var anchored = new Regex($@"^\s*(?:Error:\s*)?{pattern}\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        return lines.Any(l => anchored.IsMatch(l));
    }

    /// <summary>`exit N` plus the last non-blank stderr line, for a turn that ended without a result.</summary>
    public static string NoResult(IReadOnlyList<string> stderr, int exitCode)
    {
        var last = stderr.LastOrDefault(l => !string.IsNullOrWhiteSpace(l));
        var exit = exitCode.ToString(CultureInfo.InvariantCulture);
        return last is null ? $"exit {exit} without a result" : $"exit {exit} without a result: {OneLine(last)}";
    }

    /// <summary>
    /// Errors common to every CLI: `trusted` needs `acceptRisk`; a rule is data, never an option (adapters.md
    /// "Rule safety"): not empty, not starting with '-', no control characters.
    /// </summary>
    public static List<(string Field, string Message)> CommonErrors(AgentSpec agent, bool supportsReasoningEffort = false)
    {
        var errors = new List<(string, string)>();
        if (agent.ReasoningEffort is not null && !supportsReasoningEffort)
            errors.Add(("reasoningEffort", $"the {agent.Cli} CLI has no reasoning effort option: remove the field"));
        if (agent.Permissions == PermissionProfile.Trusted && !agent.AcceptRisk)
            errors.Add(("acceptRisk", "the trusted profile requires acceptRisk: true"));
        if (agent.Model is not null && ValueError(agent.Model, "a model") is { } modelError)
            errors.Add(("model", modelError));
        AddRuleErrors(errors, "allow", agent.Allow);
        AddRuleErrors(errors, "deny", agent.Deny);
        return errors;
    }

    static void AddRuleErrors(List<(string, string)> errors, string field, IReadOnlyList<string> rules)
    {
        for (var j = 0; j < rules.Count; j++)
        {
            if (RuleError(rules[j]) is { } message)
                errors.Add(($"{field}[{j.ToString(CultureInfo.InvariantCulture)}]", message));
        }
    }

    /// <summary>Why a rule cannot be passed to a CLI, or null when it is safe.</summary>
    public static string? RuleError(string rule) => ValueError(rule, "a rule");

    /// <summary>Why a value passed to a CLI (rule, model) could be read as something else, or null when it is safe.</summary>
    static string? ValueError(string value, string what)
    {
        if (string.IsNullOrWhiteSpace(value))
            return $"{what} cannot be empty";
        if (value.StartsWith('-'))
            return $"'{value}' starts with '-': {what} cannot be a command-line option";
        if (value.Any(char.IsControl))
            return $"{what} cannot contain control characters (line breaks, tabs, …)";
        return null;
    }

    /// <summary>
    /// Refuses to build an invocation that would weaken permissions: `trusted` without `acceptRisk`, or a rule that
    /// could be read as an option, a model that could. Callers validate first; this holds even when they did not.
    /// </summary>
    public static void EnsureBuildable(AgentSpec agent)
    {
        if (agent.Permissions == PermissionProfile.Trusted && !agent.AcceptRisk)
            throw new InvalidOperationException($"Agent '{agent.Name}': the trusted profile requires acceptRisk: true.");
        if (agent.Model is not null && ValueError(agent.Model, "a model") is { } modelError)
            throw new InvalidOperationException($"Agent '{agent.Name}': {modelError}.");
        if (agent.Allow.Concat(agent.Deny).FirstOrDefault(r => RuleError(r) is not null) is { } unsafeRule)
            throw new InvalidOperationException($"Agent '{agent.Name}': {RuleError(unsafeRule)}.");
    }

    public static string Plural(long n, string one) =>
        $"{n.ToString(CultureInfo.InvariantCulture)} {one}{(n == 1 ? "" : "s")}";
}
