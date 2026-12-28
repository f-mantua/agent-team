using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentTeam.Cli.Runner.Permit;

/// <summary>
/// Whether an allow rule written by the human covers an action: such an action is in no category (010, human's choice 3).
/// It reads only the plain forms of each CLI's rules. A form it does not know covers nothing, so the action asks.
/// </summary>
public sealed partial class AllowCover(AgentSpec agent, SensitivePaths paths)
{
    [GeneratedRegex(@"^(?<tool>[A-Za-z_][A-Za-z0-9_-]*)(\((?<arg>.+)\))?\z")]
    private static partial Regex Rule();

    static readonly HashSet<string> ReadTools = new(StringComparer.Ordinal) { "Read", "Grep", "Glob", "LS", "NotebookRead" };

    bool Copilot => agent.Cli == "copilot";

    IEnumerable<(string Tool, string? Arg)> Rules => agent.Allow.Select(r => Rule().Match(r)).Where(m => m.Success)
        .Select(m => (m.Groups["tool"].Value, m.Groups["arg"].Success ? m.Groups["arg"].Value.Trim() : null));

    /// <summary>Every command is allowed.</summary>
    public bool AnyCommand => Rules.Any(r => r.Tool == (Copilot ? "shell" : "Bash") && r.Arg is null or "*");

    /// <summary>One command, without its redirections; <paramref name="words"/> as the shell passes them.</summary>
    public bool Command(IReadOnlyList<string> words)
    {
        if (words.Count == 0)
        {
            return false;
        }
        if (Copilot)
        {
            var input = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["command"] = string.Join(' ', words) });
            return CopilotRules.MatchesAny(agent.Allow, "bash", input);
        }
        return Rules.Any(r => r.Tool == "Bash" && r.Arg is { } arg && Prefix(arg, words));
    }

    static bool Prefix(string rule, IReadOnlyList<string> words)
    {
        var open = rule.EndsWith(":*", StringComparison.Ordinal) || rule.EndsWith(" *", StringComparison.Ordinal);
        var wanted = (open ? rule[..^2] : rule).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return wanted.Length > 0 && !wanted.Any(w => w.Contains('*'))
            && (open ? words.Count >= wanted.Length : words.Count == wanted.Length)
            && wanted.SequenceEqual(words.Take(wanted.Length), StringComparer.Ordinal);
    }

    /// <summary>A file tool on <paramref name="realPath"/>.</summary>
    public bool File(string tool, bool writes, string realPath)
    {
        if (Copilot)
        {
            // Below the worktree only its own part counts: a rule on `src/**` must not match a folder above it.
            var shown = paths.IsInside(realPath) ? realPath[paths.Root.Length..].TrimStart('/', '\\') : realPath;
            var input = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["path"] = shown });
            return writes && CopilotRules.MatchesAny(agent.Allow, tool, input);
        }
        return Rules.Any(r => (writes ? r.Tool == "Edit" || r.Tool == tool : r.Tool == tool || (r.Tool == "Read" && ReadTools.Contains(tool)))
            && (r.Arg is null || MatchesPath(r.Arg, realPath)));
    }

    bool MatchesPath(string rule, string realPath)
    {
        var glob = rule.StartsWith("//", StringComparison.Ordinal) ? rule[1..]
            : rule.StartsWith("~/", StringComparison.Ordinal)
                ? WiderPermissions.RealPath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) + rule[1..]
            : $"{paths.Root}/{(rule.StartsWith("./", StringComparison.Ordinal) ? rule[2..] : rule.TrimStart('/'))}";
        return Regex.IsMatch(realPath.Replace('\\', '/'), "^" + CopilotRules.GlobToRegex(glob.Replace('\\', '/')) + @"\z", RegexOptions.CultureInvariant);
    }

    /// <summary>Any other tool, by name; `WebFetch(domain:host)` for the exact host.</summary>
    public bool Tool(string tool, string? url)
    {
        if (Copilot)
        {
            return CopilotRules.MatchesAny(agent.Allow, tool, JsonDocument.Parse("{}").RootElement);
        }
        return Rules.Any(r => (r.Tool == tool || (r.Tool.StartsWith("mcp__", StringComparison.Ordinal) && tool.StartsWith(r.Tool + "__", StringComparison.Ordinal)))
            && (r.Arg is null || (r.Arg.StartsWith("domain:", StringComparison.Ordinal) && Uri.TryCreate(url, UriKind.Absolute, out var uri)
                && uri.Host.Equals(r.Arg["domain:".Length..], StringComparison.OrdinalIgnoreCase))));
    }
}
