using System.Text.RegularExpressions;

namespace AgentTeam.Cli.Runner.Permit;

/// <summary>Patterns that a program matches itself with names at any depth: `rg -g`, `grep --include`, a pathspec of git.</summary>
public sealed partial class SensitivePaths
{
    const int MaxAlternatives = 200;

    [GeneratedRegex(@"\{([^{}]*)\}")]
    private static partial Regex Braces();

    [GeneratedRegex(@"\[(?>[!^]?)[^\]\[]+\]")]
    private static partial Regex PlainSet();

    [GeneratedRegex(@"^\*(?:\.[A-Za-z0-9_-]+)+\z")]
    private static partial Regex OnlyExtension();

    /// <summary>
    /// Whether <paramref name="filter"/>, used below <paramref name="folder"/>, can match credentials or the settings and
    /// rules of agents. A name counts whether it exists or not; `*`, `**` and `*.md` only for the files that are there, or
    /// every such filter would count. Null when nobody can tell.
    /// </summary>
    public (bool Secrets, bool Settings)? Reached(string filter, string folder)
    {
        // `\.env` is `.env`.
        if (Alternatives(filter.Replace("\\", "", StringComparison.Ordinal)) is not { } patterns || SecretsIn(folder, hidden: true, links: false) is not { } there)
        {
            return null;
        }
        var (secrets, settings) = (false, false);
        foreach (var parts in patterns.Select(p => p.Split('/', StringSplitOptions.RemoveEmptyEntries)))
        {
            var path = Resolve(string.Join('/', parts), folder);
            secrets |= IsSecret(path);
            settings |= parts.Length > 0 && IsProtected(path);
            foreach (var part in parts.Where(p => p.Trim('*').Length > 0))
            {
                var match = NameMatch(OnlyExtension().IsMatch(part) ? part[1..] : part);
                foreach (var name in KnownNames.Where(n => match.IsMatch(n)))
                {
                    secrets |= IsSecretName(name);
                    settings |= !IsSecretName(name);
                }
            }
            var last = NameMatch(parts.LastOrDefault() ?? "*");
            // What a credential folder holds has any name.
            secrets |= there.Exists(f => last.IsMatch(Path.GetFileName(f)) || Directory.Exists(f));
            if (parts is [] or [_] or ["**", _])
            {
                settings |= Directory.Exists(folder) && ProtectedNames.Append(".github").Any(n => last.IsMatch(n) && Path.Exists(Path.Combine(folder, n)));
            }
        }
        return (secrets, settings);
    }

    /// <summary>A set is taken as any character, and one that is not plain as any text: more matches, never fewer.</summary>
    static Regex NameMatch(string pattern)
    {
        var text = PlainSet().Replace(pattern, "?");
        text = text.IndexOf('[') is >= 0 and var at ? text[..at] + "*" : text;
        return new("^" + string.Concat(text.Select(c => c switch { '*' => ".*", '?' => ".", _ => Regex.Escape(c.ToString()) })) + @"\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    }

    /// <summary>`*.{ts,tsx}` as `*.ts` and `*.tsx`; null when there are too many or the braces do not match.</summary>
    static List<string>? Alternatives(string text)
    {
        var done = new List<string>();
        var pending = new Stack<string>([text]);
        while (pending.TryPop(out var next))
        {
            var braces = Braces().Match(next);
            if (!braces.Success)
            {
                if (next.IndexOfAny(['{', '}']) >= 0)
                {
                    return null;
                }
                done.Add(next);
            }
            else
            {
                foreach (var choice in braces.Groups[1].Value.Split(','))
                {
                    pending.Push(next[..braces.Index] + choice + next[(braces.Index + braces.Length)..]);
                }
            }
            if (done.Count + pending.Count > MaxAlternatives)
            {
                return null;
            }
        }
        return done;
    }
}
