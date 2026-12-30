using System.Text;
using System.Text.RegularExpressions;

namespace AgentTeam.Cli.Runner.Permit;

/// <summary>
/// What the `.gitignore` files of a repository leave out (T-81), read as git reads them: the deepest file wins, and in one file
/// the last line. The settings of the user and .git/info/exclude are not read. A line that cannot be read leaves nothing out or, when
/// <paramref name="wide"/> (the question is what is ignored, not what is taken), everything.
/// </summary>
public sealed class GitIgnore(string root, bool wide = false)
{
    sealed record Rule(Regex Pattern, bool Negated, bool FolderOnly);

    readonly Dictionary<string, List<Rule>> _rules = new(StringComparer.Ordinal);

    /// <summary>Whether a line leaves out <paramref name="path"/> itself; its folder is asked about apart.</summary>
    public bool Matches(string path, bool isFolder)
    {
        for (var folder = Path.GetDirectoryName(path); folder is not null; folder = Path.GetDirectoryName(folder))
        {
            var name = Path.GetRelativePath(folder, path).Replace('\\', '/');
            if (Rules(folder).FindLast(r => (isFolder || !r.FolderOnly) && r.Pattern.IsMatch(name)) is { } rule)
            {
                return !rule.Negated;
            }
            if (folder == root)
            {
                break;
            }
        }
        return false;
    }

    /// <summary>The same with the folders above it: nothing in an ignored folder comes back.</summary>
    public bool Ignored(string path, bool isFolder)
    {
        for (var at = Path.GetDirectoryName(path); at is not null && at.Length > root.Length; at = Path.GetDirectoryName(at))
        {
            if (Matches(at, isFolder: true))
            {
                return true;
            }
        }
        return path != root && Matches(path, isFolder);
    }

    List<Rule> Rules(string folder)
    {
        if (_rules.TryGetValue(folder, out var known))
        {
            return known;
        }
        var file = new FileInfo(Path.Combine(folder, ".gitignore"));
        // git does not follow a link here.
        return _rules[folder] = file.Exists && file.LinkTarget is null ? [.. File.ReadAllLines(file.FullName).Select(Read).OfType<Rule>()] : [];
    }

    Rule? Read(string line)
    {
        while (line.EndsWith(' ') && !line.EndsWith("\\ ", StringComparison.Ordinal))
        {
            line = line[..^1];
        }
        if (line.Length == 0 || line[0] == '#')
        {
            return null;
        }
        var negated = line[0] == '!';
        line = negated ? line[1..] : line;
        var folderOnly = line.EndsWith('/') && !line.EndsWith("//", StringComparison.Ordinal);
        line = folderOnly ? line[..^1] : line;
        if (line.Length == 0)
        {
            return null;
        }
        // With a slash before its end the line starts at the folder of the file, else it is a name at any depth.
        var start = line.Contains('/') ? "^" : "^(?:.*/)?";
        try
        {
            if (line.Contains("//", StringComparison.Ordinal) || line.Split('/').Any(p => p != "**" && p.Contains("**", StringComparison.Ordinal))
                || (line.Length - line.TrimEnd('\\').Length) % 2 == 1)
            {
                throw new ArgumentException("a form that git reads in its own way");
            }
            return Translate(line.TrimStart('/')) is { } pattern
                ? new(new Regex(start + pattern + @"\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking | RegexOptions.Singleline), negated, folderOnly)
                : null;
        }
        catch (ArgumentException)
        {
            return negated != wide ? new(new Regex(""), negated, false) : null;
        }
    }

    /// <summary>Null for a pattern that git matches with nothing.</summary>
    /// <exception cref="ArgumentException">A set that is not read here.</exception>
    static string? Translate(string line)
    {
        var text = new StringBuilder();
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            var starts = i == 0 || line[i - 1] == '/';
            if (starts && string.CompareOrdinal(line, i, "**/", 0, 3) == 0)
            {
                text.Append("(?:.*/)?");
                i += 2;
            }
            else if (starts && i > 0 && line[i..] == "**")
            {
                text.Append(".+");
                i++;
            }
            else if (c == '*')
            {
                text.Append("[^/]*");
            }
            else if (c == '?')
            {
                text.Append("[^/]");
            }
            else if (c == '[')
            {
                var end = line.IndexOf(']', Math.Min(i + 2, line.Length));
                if (end < 0)
                {
                    return null;
                }
                var set = line[(i + 1)..end];
                var not = set[0] is '!' or '^';
                set = not ? set[1..] : set;
                if (set.Length == 0 || !set.All(x => char.IsAsciiLetterOrDigit(x) || x is '-' or '_' or '.'))
                {
                    throw new ArgumentException("a set with more than plain characters");
                }
                text.Append(not ? "[^/" : "[").Append(set).Append(']');
                i = end;
            }
            else
            {
                text.Append(Regex.Escape((c == '\\' && i + 1 < line.Length ? line[++i] : c).ToString()));
            }
        }
        return text.ToString();
    }
}
