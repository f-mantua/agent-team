using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;
using AgentTeam.Runner;

namespace AgentTeam.Cli.Console.Model;

/// <summary>What an activity line is about: the view picks its mark and colour (contracts/console-ui.md "Activity").</summary>
public enum ActivityKind
{
    /// <summary>A runner event, another tool, a CLI result.</summary>
    Event,
    Say,
    Command,
    Edit,
    Tests,
    Error,

    /// <summary>The outcome of a permission question.</summary>
    Permission,

    /// <summary>A permission question.</summary>
    Question,
    Message,
}

/// <summary>
/// One activity line: <paramref name="Text"/> on one escaped line, <paramref name="Full"/> the whole escaped text
/// (built only when it is opened).
/// </summary>
public sealed record Activity(string Key, DateTimeOffset At, ActivityKind Kind, string Text, Func<string> Full)
{
    /// <summary>Enter on the project screen opens it: a message or a permission question.</summary>
    public bool Opens => Kind is ActivityKind.Message or ActivityKind.Question;
}

/// <summary>
/// T-41: an agent's live activity: its runner log (<see cref="AgentLog.Activities"/>), the messages it received and its
/// permission questions, in time order.
/// </summary>
public static class AgentActivity
{
    /// <summary>Enough for one line on any terminal: a long body is not escaped whole at every refresh.</summary>
    private const int LineText = 1000;

    public static IReadOnlyList<Activity> For(string agent, IReadOnlyList<Activity> log, IReadOnlyList<MessageDto> feed,
        IEnumerable<PendingQuestion> pending)
    {
        var lines = new List<Activity>(log);
        var asked = new HashSet<string>(StringComparer.Ordinal);
        foreach (var message in feed)
        {
            if (IsPermissionQuestion(message) && SameAgent(message.From, agent))
            {
                asked.Add(message.Id);
                lines.Add(new("msg:" + message.Id, message.CreatedAt, ActivityKind.Question, "permission: " + OneLine(RequestText.Short(message.Body, agent)), () => FullText(message)));
            }
            else if (IsTo(message, agent))
            {
                lines.Add(new("msg:" + message.Id, message.CreatedAt, ActivityKind.Message, $"{Name(message.From)}: {OneLine(message.Body)}", () => FullText(message)));
            }
        }
        foreach (var question in pending.Where(q => q.Agent == agent && !asked.Contains(q.QuestionId)))
        {
            // Not in the feed (offline, or not arrived yet): what the runner's files say.
            var request = question.Request ?? question.Tool;
            lines.Add(new("msg:" + question.QuestionId, question.Since, ActivityKind.Question, "permission: " + OneLine(RequestText.Short(request, agent)), () => ConsoleText.Safe(request)));
        }
        return [.. lines.OrderBy(l => l.At)]; // stable: lines of the same moment keep their order
    }

    /// <summary>A message on one feed line: sender → recipients: body.</summary>
    public static string FeedLine(MessageDto message) =>
        $"{Name(message.From)} → {string.Join(", ", message.To.Select(Name))}: {OneLine(message.Body)}";

    /// <summary>The whole message, escaped, with who, what and when above the body.</summary>
    public static string FullText(MessageDto message)
    {
        var at = message.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        return $"{Title(message)}\n{message.Type.ToString().ToLowerInvariant()} · {ConsoleText.SafeOneLine(message.Thread)} · {at}\n\n{ConsoleText.Safe(message.Body)}";
    }

    public static string Title(MessageDto message) => $"{Name(message.From)} → {string.Join(", ", message.To.Select(Name))}";

    /// <summary>An address as shown: the default team goes without saying.</summary>
    public static string Name(string address) =>
        ConsoleText.SafeOneLine(address.EndsWith("@default", StringComparison.Ordinal) && address.Length > "@default".Length ? address[..^"@default".Length] : address);

    /// <summary>The same agent, with or without its team (names are unique in a project).</summary>
    public static bool SameAgent(string? address, string agent) =>
        address is not null && (address == agent || address.StartsWith(agent + "@", StringComparison.Ordinal));

    /// <summary>`team permit` sets an end on its questions; an agent's own question has none.</summary>
    private static bool IsPermissionQuestion(MessageDto message) => message is { Type: MessageType.Question, ExpiresAt: not null };

    private static bool IsTo(MessageDto message, string agent) =>
        (message.Recipients.Count > 0 ? message.Recipients : message.To).Any(r => SameAgent(r, agent));

    internal static string OneLine(string text) => ConsoleText.SafeOneLine(text.Length > LineText ? text[..LineText] : text);
}

/// <summary>
/// Turns runner log lines into <see cref="Activity"/>s, in order: it remembers the last command to know whether an output
/// is a test run's. The wording of CLI lines comes from the adapters' Describe, as in `team logs`.
/// </summary>
public sealed partial class ActivityReader
{
    private static readonly string[] Shells = ["bash", "shell", "powershell"];
    private static readonly string[] Editors = ["edit", "multiedit", "write", "notebookedit", "create", "str_replace", "str_replace_editor", "apply_patch"];

    /// <summary>Told by their own lines (messages), or said by the agent's state (waiting).</summary>
    private static readonly string[] SkippedEvents = ["messages", "waiting", "permission_answer"];

    private DateTimeOffset last;
    private long count;
    private bool testing;

    /// <summary>The activity of a log line; null when it shows nothing.</summary>
    public Activity? Read(string line, Func<string, string?>? describeCli)
    {
        if (RunnerLog.Parse(line) is not { } entry)
        {
            return null;
        }
        if (DateTimeOffset.TryParse(Str(entry["ts"]), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
        {
            last = at;
        }
        count++;
        var shown = Str(entry["kind"]) == "runner" ? Event(entry, line) : Cli(entry, line, describeCli);
        if (shown is not { } s)
        {
            return null;
        }
        var full = s.Full ?? s.Text;
        return new("log:" + count.ToString(CultureInfo.InvariantCulture), last, s.Kind, AgentActivity.OneLine(s.Text), () => ConsoleText.Safe(full));
    }

    private static (ActivityKind Kind, string Text, string? Full)? Event(JsonObject entry, string line)
    {
        var name = Str(entry["event"]);
        if (name is not null && SkippedEvents.Contains(name, StringComparer.Ordinal))
        {
            return null;
        }
        if (name == "permission")
        {
            var outcome = Str(entry["verdict"]) == "allow" ? "allowed" : "denied";
            return (ActivityKind.Permission, $"permission {outcome} ({Str(entry["by"]) ?? "?"})", null);
        }
        return RunnerEventText.Describe(entry, null) is { } text
            ? (name == "failed" ? ActivityKind.Error : ActivityKind.Event, FullText.Of(text, line), null)
            : null;
    }

    private (ActivityKind Kind, string Text, string? Full)? Cli(JsonObject entry, string line, Func<string, string?>? describeCli)
    {
        if (RunnerEventText.Describe(entry, describeCli) is not { } described)
        {
            return null;
        }
        var text = FullText.Of(described, line);
        if (Str(entry["kind"]) == "cli_err")
        {
            return (ActivityKind.Event, text, null);
        }
        if (After(text, "say: ") is { } words)
        {
            return (ActivityKind.Say, words, null);
        }
        if (After(text, "run: ") is { } run)
        {
            return Command(FullText.Command(run, line));
        }
        var toolFailed = text == "tool error" || text.StartsWith("tool error: ", StringComparison.Ordinal);
        if (!toolFailed && ToolCall().Match(text) is { Success: true } call)
        {
            var (tool, argument) = (call.Groups[1].Value, call.Groups[2].Value);
            if (Shells.Contains(tool, StringComparer.OrdinalIgnoreCase))
            {
                return Command(FullText.Command(argument, line));
            }
            return Editors.Contains(tool, StringComparer.OrdinalIgnoreCase)
                ? (ActivityKind.Edit, argument[(argument.LastIndexOfAny(['/', '\\']) + 1)..], argument)
                : (ActivityKind.Event, $"{tool}: {argument}", null);
        }
        var failed = toolFailed || (ExitCode().Match(text) is { Success: true } exit && exit.Groups[1].Value != "0");
        if (!failed && text != "tool ok" && !ExitCode().IsMatch(text))
        {
            return (ActivityKind.Event, text, null);
        }
        var error = After(text, "tool error: ") ?? text;
        if (testing && Str(entry["line"]) is { } output && TestResult(output) is { } result)
        {
            // A run can fail without a failed test (collection errors, a crash): what passed is not the whole story.
            return (ActivityKind.Tests, failed && !result.Contains('✗', StringComparison.Ordinal) ? $"{result}  ✗ {error}" : result, null);
        }
        // A command or tool that worked needs no line of its own.
        return failed ? (ActivityKind.Error, error, null) : null;
    }

    private (ActivityKind Kind, string Text, string? Full)? Command(string command)
    {
        var inner = ShellWrapper().Match(command) is { Success: true } wrapped ? wrapped.Groups[2].Value : command;
        testing = TestCommand().IsMatch(WithoutQuotes(inner));
        return (ActivityKind.Command, inner, command);
    }

    /// <summary>
    /// The command with each quoted text as '' (it holds arguments, such as a commit message, not commands), escaped
    /// characters left out and continued lines joined. One pass: a long command does not hold the screen.
    /// </summary>
    private static string WithoutQuotes(string command)
    {
        var text = new StringBuilder(command.Length);
        var (noSingle, noDouble) = (false, false); // no closing quote ahead: the quote is a plain character (an apostrophe)
        for (var i = 0; i < command.Length; i++)
        {
            var c = command[i];
            if (c == '\\')
            {
                i++;
                text.Append(i < command.Length && command[i] is '\n' or '\r' ? ' ' : '_');
                continue;
            }
            var end = c == '\'' && !noSingle ? command.IndexOf('\'', i + 1) : c == '"' && !noDouble ? ClosingQuote(command, i + 1) : 0;
            if (end > 0)
            {
                text.Append("''");
                i = end;
                continue;
            }
            noSingle |= c == '\'';
            noDouble |= c == '"';
            text.Append(c);
        }
        return text.ToString();
    }

    private static int ClosingQuote(string text, int from)
    {
        for (var i = from; i < text.Length; i++)
        {
            if (text[i] == '"')
            {
                return i;
            }
            if (text[i] == '\\')
            {
                i++;
            }
        }
        return -1;
    }

    /// <summary>
    /// "✓ n passed  ✗ m failed" from a test run's output (the CLI's raw JSON line, which may hold the output twice);
    /// null when it has no summary. VSTest prints one line per assembly: those are added up; else the last count wins.
    /// </summary>
    private static string? TestResult(string output)
    {
        long passed, failed;
        var assemblies = VsTest().Matches(output).DistinctBy(m => m.Value).ToList();
        if (assemblies.Count > 0)
        {
            failed = assemblies.Sum(m => Number(m.Groups[1].Value));
            passed = assemblies.Sum(m => Number(m.Groups[2].Value));
        }
        else
        {
            var (p, f) = (Passed().Matches(output), Failed().Matches(output));
            if (p.Count + f.Count == 0)
            {
                return null;
            }
            passed = p.Count > 0 ? Number(p[^1].Groups[1].Value + p[^1].Groups[2].Value) : 0;
            failed = f.Count > 0 ? Number(f[^1].Groups[1].Value + f[^1].Groups[2].Value) : 0;
        }
        var parts = new List<string>();
        if (passed > 0 || failed == 0)
        {
            parts.Add($"✓ {passed.ToString(CultureInfo.InvariantCulture)} passed");
        }
        if (failed > 0)
        {
            parts.Add($"✗ {failed.ToString(CultureInfo.InvariantCulture)} failed");
        }
        return string.Join("  ", parts);
    }

    private static long Number(string digits) => long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;

    private static string? After(string text, string prefix) => text.StartsWith(prefix, StringComparison.Ordinal) ? text[prefix.Length..] : null;

    private static string? Str(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    [GeneratedRegex(@"^tool ([^\s:]+): (.*)$", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex ToolCall();

    [GeneratedRegex(@"^exit (\d+|\?)", RegexOptions.CultureInvariant)]
    private static partial Regex ExitCode();

    /// <summary>Codex runs everything as `/bin/bash -lc '…'`.</summary>
    [GeneratedRegex(@"^(?:/usr)?(?:/bin/)?(?:ba|z)?sh -l?c (['""])(.*)\1$", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex ShellWrapper();

    /// <summary>
    /// A test runner where a command starts: at the beginning or after a separator, behind variables (`CI=1`) and
    /// launchers (`npx`, `timeout 60`, `python -m`), with or without a folder. Nothing in it crosses a separator and the
    /// launchers never backtrack, so the time grows with the length only.
    /// </summary>
    [GeneratedRegex("""
        (?:^|[;&|(\n])[ \t\r]*
        (?>(?:(?:
            \w+=[^\s;&|()]* | sudo | env | time | npx | bunx
          | timeout[ \t]+(?:-[^\s;&|()]+[ \t]+)*[^\s;&|()]+
          | (?:uv|poetry|pipenv)[ \t]+run | (?:pnpm|yarn|npm|bundle)[ \t]+exec
          | (?:[^\s;&|()]*/)?python[\d.]*[ \t]+-m
        )[ \t]+)*)
        (?:[^\s;&|()]*/)?
        (?:
            pytest | py\.test | unittest | tox | vitest | jest | mocha | rspec | phpunit | ctest
          | [\w.-]*(?:tests?|check)\.(?:sh|ps1)
          | (?:dotnet|go|cargo|npm|pnpm|yarn|bun|deno|mvnw?|gradlew?|make|mix|swift|playwright)
            (?:[ \t]+-[^\s;&|()]+(?:[ \t]+[^\s;&|()-][^\s;&|()]*)?)*? (?:[ \t]+run)? [ \t]+(?:test|vstest|nextest|verify)
        )
        (?!\w)
        """, RegexOptions.CultureInvariant | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex TestCommand();

    [GeneratedRegex(@"Failed:\s*(\d+), Passed:\s*(\d+)[^\\""]*", RegexOptions.CultureInvariant)]
    private static partial Regex VsTest();

    [GeneratedRegex(@"(?<!\d)(\d+) passed|(?:[Pp]assed|[Ss]ucceeded):\s*(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex Passed();

    [GeneratedRegex(@"(?<!\d)(\d+) failed|[Ff]ailed:\s*(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex Failed();
}
