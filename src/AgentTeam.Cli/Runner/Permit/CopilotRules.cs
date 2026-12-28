using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentTeam.Cli.Runner.Permit;

/// <summary>
/// The subset of Copilot CLI allow rules that `team permit` matches itself (contracts/permit.md):
/// `shell`, `shell(cmd)`, `shell(cmd:*)`, `write`, `write(glob)`, `server`, `server(tool)`.
/// </summary>
/// <remarks>
/// A match only makes permit print nothing; Copilot then applies the same rule (passed as `--allow-tool`)
/// with its own matcher and, in `-p --no-ask-user`, denies what that rule does not cover. So a loose match here
/// can never allow more than Copilot would, and a miss only asks the human.
/// </remarks>
public static partial class CopilotRules
{
    /// <summary>Tools matched by name together with their first subcommand ("git push", "gh pr").</summary>
    static readonly HashSet<string> SubcommandTools = new(StringComparer.Ordinal)
        { "git", "gh", "npm", "pnpm", "yarn", "cargo", "go", "pip", "mvn", "gradle", "dotnet" };

    static readonly HashSet<string> ShellTools = new(StringComparer.Ordinal) { "bash", "powershell", "shell" };

    /// <summary>Copilot tools that create or modify files (matched by `write` rules).</summary>
    static readonly HashSet<string> WriteTools = new(StringComparer.Ordinal)
        { "create", "edit", "write", "str_replace", "str_replace_editor", "apply_patch" };

    static readonly HashSet<string> Kinds = new(StringComparer.Ordinal) { "shell", "write", "read", "url", "memory" };

    // \z, not $: .NET `$` also matches before a final \n (T-22).
    [GeneratedRegex(@"^shell(\((?<arg>[^()]+)\))?\z")]
    private static partial Regex ShellRule();

    [GeneratedRegex(@"^write(\((?<arg>[^()]+)\))?\z")]
    private static partial Regex WriteRule();

    [GeneratedRegex(@"^(?<server>[A-Za-z0-9_-]+)(\((?<tool>[A-Za-z0-9_-]+)\))?\z")]
    private static partial Regex ServerRule();

    /// <summary>True when <paramref name="rule"/> is in the subset permit can match (else `team up` rejects it).</summary>
    public static bool IsSupported(string rule)
    {
        if (ShellRule().IsMatch(rule) || WriteRule().IsMatch(rule))
            return true;
        var m = ServerRule().Match(rule);
        return m.Success && !Kinds.Contains(m.Groups["server"].Value);
    }

    public static bool MatchesAny(IEnumerable<string> rules, string toolName, JsonElement toolInput) =>
        rules.Any(r => Matches(r, toolName, toolInput));

    /// <summary>Whether one rule covers a permission request (`toolName` and `toolInput` of the Copilot hook).</summary>
    public static bool Matches(string rule, string toolName, JsonElement toolInput)
    {
        if (ShellRule().Match(rule) is { Success: true } shell)
            return ShellTools.Contains(toolName) && MatchesShell(shell.Groups["arg"], toolInput);
        if (WriteRule().Match(rule) is { Success: true } write)
            return WriteTools.Contains(toolName) && MatchesWrite(write.Groups["arg"], toolInput);
        if (ServerRule().Match(rule) is { Success: true } server && !Kinds.Contains(server.Groups["server"].Value))
            return MatchesMcp(server.Groups["server"].Value, server.Groups["tool"], toolName);
        return false;
    }

    static bool MatchesShell(Group arg, JsonElement input)
    {
        if (!arg.Success)
            return true;
        var words = Words(Str(input, "command"));
        if (words.Length == 0)
            return false;
        var pattern = arg.Value.Trim();
        if (pattern.EndsWith(":*", StringComparison.Ordinal))
        {
            var prefix = Words(pattern[..^2]);
            return prefix.Length > 0 && words.Length >= prefix.Length && prefix.SequenceEqual(words.Take(prefix.Length));
        }
        var name = words.Length > 1 && SubcommandTools.Contains(words[0]) && !words[1].StartsWith('-')
            ? $"{words[0]} {words[1]}"
            : words[0];
        return string.Join(' ', Words(pattern)) == name;
    }

    static bool MatchesWrite(Group arg, JsonElement input)
    {
        if (!arg.Success)
            return true;
        var path = Str(input, "path") ?? Str(input, "fileName");
        if (string.IsNullOrEmpty(path))
            return false;
        path = path.Replace('\\', '/');
        var glob = arg.Value.Trim().Replace('\\', '/');
        var absolute = glob.StartsWith('/') || (glob.Length > 1 && glob[1] == ':');
        if (glob.StartsWith("~/", StringComparison.Ordinal))
            glob = glob[2..];
        // A relative rule matches by trailing path components; an absolute one matches the whole path.
        var regex = (absolute ? "^" : "^(.*/)?") + GlobToRegex(glob) + @"\z";
        return Regex.IsMatch(path, regex, RegexOptions.CultureInvariant);
    }

    static bool MatchesMcp(string server, Group tool, string toolName)
    {
        if (tool.Success)
            return toolName == $"{server}-{tool.Value}" || toolName == $"{server}/{tool.Value}";
        return toolName.StartsWith(server + "-", StringComparison.Ordinal) || toolName.StartsWith(server + "/", StringComparison.Ordinal);
    }

    internal static string GlobToRegex(string glob)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < glob.Length; i++)
        {
            var c = glob[i];
            if (c == '*' && i + 1 < glob.Length && glob[i + 1] == '*')
            {
                // "**/" also matches no folder at all.
                if (i + 2 < glob.Length && glob[i + 2] == '/')
                {
                    sb.Append("(.*/)?");
                    i += 2;
                }
                else
                {
                    sb.Append(".*");
                    i++;
                }
            }
            else if (c == '*')
                sb.Append("[^/]*");
            else if (c == '?')
                sb.Append("[^/]");
            else if (c == '[' && glob.IndexOf(']', i + 1) is var end and > 0)
            {
                // "[*]" matches a literal character.
                sb.Append(Regex.Escape(glob[(i + 1)..end]));
                i = end;
            }
            else
                sb.Append(Regex.Escape(c.ToString()));
        }
        return sb.ToString();
    }

    static string[] Words(string? text) => text?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) ?? [];

    static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
