namespace AgentTeam.Cli.Runner.Permit;

/// <summary>Links by their own name, and the files `git add` takes (T-81).</summary>
public sealed partial class SensitivePaths
{
    /// <summary><paramref name="path"/> as `cd` of Bash reads it: `..` takes away a name, also that of a link.</summary>
    public static string ByName(string path, string cwd) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path == "~" || path.StartsWith("~/", StringComparison.Ordinal)
            ? Path.Combine(Home, path[1..].TrimStart('/')) : Path.Combine(cwd, path)));

    /// <summary>Whether <paramref name="path"/> is a link, or a folder with one in it; true when nobody can tell.</summary>
    public static bool HoldsLink(string path, bool glob, string cwd)
    {
        path = path.TrimEnd('/');
        var cut = path.LastIndexOf('/');
        var name = path[(cut + 1)..];
        if (name is "" or "." or "..")
        {
            return LinkBelow(Resolve(path.Length == 0 ? "/" : path, cwd));
        }
        if (glob && cut >= 0 && path[..cut].IndexOfAny(['*', '?', '[']) >= 0)
        {
            return true;
        }
        var folder = cut < 0 ? cwd : Resolve(path[..cut] + "/", cwd);
        if (!glob)
        {
            return IsLinkOrHoldsOne(Path.Combine(folder, name));
        }
        try
        {
            var match = NameMatch(name);
            return Directory.Exists(folder)
                && new DirectoryInfo(folder).EnumerateFileSystemInfos().Any(e => match.IsMatch(e.Name) && IsLinkOrHoldsOne(e.FullName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    static bool IsLinkOrHoldsOne(string path) => new FileInfo(path).LinkTarget is not null || LinkBelow(path);

    static bool LinkBelow(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return false;
        }
        var pending = new Stack<string>([folder]);
        var seen = 0;
        try
        {
            while (pending.TryPop(out var current))
            {
                foreach (var entry in new DirectoryInfo(current).EnumerateFileSystemInfos())
                {
                    if (++seen > MaxFiles || entry.LinkTarget is not null)
                    {
                        return true;
                    }
                    if (entry is DirectoryInfo)
                    {
                        pending.Push(entry.FullName);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
        return false;
    }

    /// <summary>Whether git stops here: a `.git` file, or a folder with `objects`, `refs` and a HEAD that names a branch or a commit.</summary>
    static bool HasGit(string folder)
    {
        var git = Path.Combine(folder, ".git");
        if (File.Exists(git))
        {
            return true;
        }
        if (!Directory.Exists(Path.Combine(git, "objects")) || !Directory.Exists(Path.Combine(git, "refs")))
        {
            return false;
        }
        try
        {
            var head = File.ReadAllText(Path.Combine(git, "HEAD")).Trim();
            return head.StartsWith("ref:", StringComparison.Ordinal) ? head[4..].TrimStart().StartsWith("refs/", StringComparison.Ordinal)
                : head.Length is 40 or 64 && head.All(char.IsAsciiHexDigit);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The folder with the `.git` that git finds from <paramref name="folder"/>, not above the worktree.</summary>
    public string RepositoryOf(string folder)
    {
        for (var at = folder; at is not null && at != Root && IsInside(at); at = Path.GetDirectoryName(at))
        {
            if (HasGit(at))
            {
                return at;
            }
        }
        return IsInside(folder) ? Root : folder;
    }

    /// <summary>
    /// Whether `git add` of <paramref name="starts"/> takes a credential file or, by <paramref name="force"/>, an ignored one.
    /// <paramref name="unread"/>: `.gitignore` changes in the same line, so it leaves nothing out. Null when there are too many files.
    /// </summary>
    public bool? Adds(IEnumerable<string> starts, string repository, bool force, bool unread)
    {
        var rules = new GitIgnore(repository, wide: force);
        var pending = new Stack<string>();
        foreach (var start in starts.Distinct().Where(s => Path.Exists(s) && s.StartsWith(repository, StringComparison.Ordinal)))
        {
            var folder = Directory.Exists(start);
            var ignored = !unread && rules.Ignored(start, folder);
            if (force && ignored)
            {
                return true;
            }
            if (folder && !ignored)
            {
                pending.Push(start);
            }
        }
        var seen = 0;
        while (pending.TryPop(out var current))
        {
            try
            {
                foreach (var entry in new DirectoryInfo(current).EnumerateFileSystemInfos())
                {
                    if (++seen > MaxFiles)
                    {
                        return null;
                    }
                    // Of a link git takes the name it leads to, not the file.
                    if (entry.Name == ".git" || entry.LinkTarget is not null)
                    {
                        continue;
                    }
                    var folder = entry is DirectoryInfo;
                    if (!unread && rules.Matches(entry.FullName, folder))
                    {
                        if (force)
                        {
                            return true;
                        }
                    }
                    else if (IsSecret(entry.FullName))
                    {
                        return true;
                    }
                    else if (folder)
                    {
                        pending.Push(entry.FullName);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // git cannot read it either.
            }
        }
        return false;
    }
}
