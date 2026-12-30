namespace AgentTeam.Cli.Runner.Permit;

/// <summary>Files by their own name, links included, and the files `git add` takes (T-81).</summary>
public sealed partial class SensitivePaths
{
    /// <summary><paramref name="path"/> as `cd` of Bash reads it: `..` takes away a name, also that of a link.</summary>
    public static string ByName(string path, string cwd) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path == "~" || path.StartsWith("~/", StringComparison.Ordinal)
            ? Path.Combine(Home, path[1..].TrimStart('/')) : Path.Combine(cwd, path)));

    /// <summary>Whether <paramref name="path"/> is <paramref name="such"/> a file, or a folder with one in it; true when nobody can tell.</summary>
    public static bool Holds(string path, bool glob, string cwd, Func<FileSystemInfo, bool> such)
    {
        path = path.TrimEnd('/');
        var cut = path.LastIndexOf('/');
        var name = path[(cut + 1)..];
        if (name is "" or "." or "..")
        {
            return Below(Resolve(path.Length == 0 ? "/" : path, cwd), such);
        }
        if (glob && cut >= 0 && path[..cut].IndexOfAny(['*', '?', '[']) >= 0)
        {
            return true;
        }
        var folder = cut < 0 ? cwd : Resolve(path[..cut] + "/", cwd);
        if (!glob)
        {
            return IsOrHolds(new FileInfo(Path.Combine(folder, name)), such);
        }
        try
        {
            var match = NameMatch(name);
            return Directory.Exists(folder)
                && new DirectoryInfo(folder).EnumerateFileSystemInfos().Any(e => match.IsMatch(e.Name) && IsOrHolds(e, such));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>Whether <paramref name="pattern"/> matches a name in <paramref name="folder"/> that is <paramref name="odd"/>.</summary>
    public static bool AnyMatch(string pattern, string folder, Func<string, bool> odd)
    {
        try
        {
            var match = NameMatch(pattern);
            return Directory.Exists(folder) && new DirectoryInfo(folder).EnumerateFileSystemInfos().Any(e => odd(e.Name) && match.IsMatch(e.Name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    static bool IsOrHolds(FileSystemInfo entry, Func<FileSystemInfo, bool> such) => such(entry) || Below(entry.FullName, such);

    static bool Below(string folder, Func<FileSystemInfo, bool> such)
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
                    if (++seen > MaxFiles || such(entry))
                    {
                        return true;
                    }
                    if (entry is DirectoryInfo && entry.LinkTarget is null)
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
            // git skips no blank at the start.
            var head = File.ReadAllText(Path.Combine(git, "HEAD")).TrimEnd();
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
    /// An empty folder, and a file that git has with the same content, are nothing to take. <paramref name="unread"/>:
    /// `.gitignore` changes in the same line, so it leaves nothing out. <paramref name="tracked"/>: only files that git
    /// has are taken; <paramref name="commit"/>: also those of the last commit, when there is no index. When the index cannot be
    /// read, git may have every credential file, ignored or not. Null when there are too many files.
    /// </summary>
    public bool? Adds(IEnumerable<string> starts, string repository, bool force, bool unread, bool tracked = false, bool commit = false)
    {
        var rules = new GitIgnore(repository, wide: force);
        var index = new GitIndex(repository);
        var known = index.Known && !(commit && index.Missing);
        var pending = new Stack<(string Folder, bool Ignored)>();
        var from = starts.Distinct().Where(s => Path.Exists(s) && s.StartsWith(repository, StringComparison.Ordinal)).ToList();
        foreach (var start in from)
        {
            var folder = Directory.Exists(start);
            var ignored = !unread && rules.Ignored(start, folder);
            if (folder && (force || !ignored || !known) && !(tracked && known))
            {
                pending.Push((start, ignored));
            }
            else if (!folder && force && ignored && !index.Unchanged(start))
            {
                return true;
            }
        }
        var seen = 0;
        while (pending.TryPop(out var current))
        {
            try
            {
                foreach (var entry in new DirectoryInfo(current.Folder).EnumerateFileSystemInfos())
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
                    var ignored = current.Ignored || (!unread && rules.Matches(entry.FullName, folder));
                    if (ignored && !force && known)
                    {
                        continue;
                    }
                    if (folder)
                    {
                        pending.Push((entry.FullName, ignored));
                    }
                    else if (((ignored && force) || IsSecret(entry.FullName)) && !index.Unchanged(entry.FullName))
                    {
                        return true;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // git cannot read it either.
            }
        }
        // `.gitignore` says nothing about a file that git has: its changes are taken.
        return index.Files.Any(f => IsSecret(f) && from.Exists(s => s == f || f.StartsWith(Path.TrimEndingDirectorySeparator(s) + "/", StringComparison.Ordinal))
            && File.Exists(f) && !index.Unchanged(f));
    }
}
