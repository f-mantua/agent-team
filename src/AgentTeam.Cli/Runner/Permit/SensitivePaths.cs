using System.Text.RegularExpressions;

namespace AgentTeam.Cli.Runner.Permit;

/// <summary>
/// Paths of an action, as the operating system would reach them, and which of them hold credentials or decide what agents
/// may do (010, contracts/delegation.md §2). Names are compared without case: some file systems ignore it.
/// </summary>
public sealed partial class SensitivePaths(string root)
{
    /// <summary>More matches of a wildcard, or files in a search, than this: nobody can say what the command touches.</summary>
    public const int MaxFiles = 20_000;

    static readonly HashSet<string> SecretNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ssh", ".aws", ".azure", ".gnupg", ".kube", ".agent-team", ".netrc", "_netrc", ".npmrc", ".pypirc", ".pgpass", ".git-credentials",
        ".credentials.json", "credentials", "credentials.json", "credentials.toml", "secrets.json",
    };

    static readonly string[] SecretSuffixes = [".pem", ".key", ".pfx", ".p12", ".jks", ".keystore", ".kdbx"];
    static readonly string[] SecretPrefixes = [".env", "id_rsa", "id_dsa", "id_ecdsa", "id_ed25519", "client_secret"];

    static readonly (string Folder, string Name)[] SecretPairs =
        [(".config", "gh"), (".config", "gcloud"), (".docker", "config.json"), (".codex", "auth.json"), ("etc", "shadow")];

    static readonly HashSet<string> ProtectedNames = new(StringComparer.OrdinalIgnoreCase)
        { ".team", "TEAM.md", "CLAUDE.md", "AGENTS.md", ".claude", ".claude.json", ".mcp.json", ".git", ".gitconfig", ".copilot", ".codex" };

    /// <summary>Hidden names a wildcard such as `.e*` could mean, whether the files exist or not.</summary>
    static readonly string[] HiddenNames =
        [.. SecretNames.Concat(ProtectedNames).Where(n => n.StartsWith('.')), ".env", ".env.local", ".github"];

    /// <summary>Names a filter is tried with, whether the files exist or not.</summary>
    static readonly string[] KnownNames =
        [.. SecretNames, .. ProtectedNames, ".env", ".env.local", ".github", "id_rsa", "id_ed25519", "client_secret.json"];

    public string Root { get; } = root;

    static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary><paramref name="path"/> written in <paramref name="cwd"/>, links resolved before `..`.</summary>
    public static string Resolve(string path, string cwd)
    {
        if (path == "~" || path.StartsWith("~/", StringComparison.Ordinal))
        {
            path = Path.Combine(Home, path[1..].TrimStart('/'));
        }
        return WiderPermissions.RealPath(Path.Combine(cwd, path));
    }

    public bool IsInside(string realPath) =>
        realPath == Root || realPath.StartsWith(Path.EndsInDirectorySeparator(Root) ? Root : Root + Path.DirectorySeparatorChar,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    public bool IsRootOrAbove(string realPath) =>
        realPath == Root || Root.StartsWith(Path.TrimEndingDirectorySeparator(realPath) + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    /// <summary>
    /// Whether git, started in <paramref name="folder"/>, may take a folder without `.git` for a repository: then the settings
    /// in it, which are ordinary files that anybody may write, name programs to run. A `.git` that is no repository does not
    /// stop git (T-82).
    /// </summary>
    public bool InPlantedRepository(string folder)
    {
        for (var at = folder; at is not null && IsInside(at) && !HasGit(at); at = Path.GetDirectoryName(at))
        {
            if (Path.Exists(Path.Combine(at, "HEAD")))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>The names that matter: below the worktree when inside it (its own location says nothing), else all.</summary>
    string[] Parts(string realPath) =>
        (IsInside(realPath) ? realPath[Root.Length..] : realPath)
        .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);

    static bool IsSecretName(string name) =>
        SecretNames.Contains(name)
        || SecretPrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase))
        || SecretSuffixes.Any(s => name.Length > s.Length && name.EndsWith(s, StringComparison.OrdinalIgnoreCase));

    static bool HasPair(string[] parts, string folder, string name)
    {
        for (var i = 1; i < parts.Length; i++)
        {
            if (parts[i].Equals(name, StringComparison.OrdinalIgnoreCase) && parts[i - 1].Equals(folder, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public bool IsSecret(string realPath)
    {
        var parts = Parts(realPath);
        return parts.Any(IsSecretName) || SecretPairs.Any(p => HasPair(parts, p.Folder, p.Name))
            || (parts.Length > 2 && parts[0] == "proc" && parts[^1] == "environ");
    }

    /// <summary>Settings, hooks and the instructions of agents, or a folder that holds them: what must not change unseen.</summary>
    public bool IsProtected(string realPath)
    {
        var parts = Parts(realPath);
        return parts.Any(ProtectedNames.Contains) || HasPair(parts, ".github", "hooks") || HasPair(parts, ".github", "copilot-instructions.md")
            || (parts.Length > 0 && parts[^1].Equals(".github", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Whether <paramref name="folder"/> has settings or hooks of agents directly in it.</summary>
    public static bool HoldsSettings(string folder) =>
        Directory.Exists(folder) && ProtectedNames.Append(".github").Any(n => Path.Exists(Path.Combine(folder, n)));

    /// <summary>
    /// The files <paramref name="path"/> names in <paramref name="cwd"/>: itself or, with wildcards, also what they match now
    /// and the sensitive hidden names they could match. Null when there are too many.
    /// </summary>
    public List<string>? Expand(string path, bool glob, string cwd)
    {
        var found = new List<string> { Resolve(path, cwd) };
        return !glob || ExpandInto(found, path, cwd) ? found : null;
    }

    static bool ExpandInto(List<string> found, string path, string cwd)
    {
        var parts = path.Split('/');
        var at = Array.FindIndex(parts, p => p.IndexOfAny(['*', '?', '[']) >= 0);
        if (at < 0)
        {
            found.Add(Resolve(path, cwd));
            return found.Count <= MaxFiles;
        }
        var folder = at == 0 ? cwd : Resolve(string.Join('/', parts[..at]) + "/", cwd);
        var rest = string.Join('/', parts[(at + 1)..]);
        // A set such as [ab] is taken as any character: more matches, never fewer.
        var pattern = "^" + string.Concat(Regex.Replace(parts[at], @"\[[^\]]*\]", "?")
            .Select(c => c switch { '*' => ".*", '?' => ".", _ => Regex.Escape(c.ToString()) })) + @"\z";
        var hidden = parts[at].StartsWith('.');
        IEnumerable<string> names = hidden ? HiddenNames : [];
        try
        {
            if (Directory.Exists(folder))
            {
                names = names.Concat(new DirectoryInfo(folder).EnumerateFileSystemInfos().Select(e => e.Name));
            }
            foreach (var name in names.Where(n => (hidden || !n.StartsWith('.')) && Regex.IsMatch(n, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)))
            {
                if (!ExpandInto(found, rest.Length > 0 ? $"{name}/{rest}" : name, folder))
                {
                    return false;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        return found.Count <= MaxFiles;
    }

    /// <summary>
    /// The credential files and folders a recursive search of <paramref name="folder"/> would read; null when it is too large
    /// to tell. Generated folders are skipped, and so are hidden names and links unless the search takes them; then a link out
    /// of the worktree is among the files.
    /// </summary>
    public List<string>? SecretsIn(string folder, bool hidden, bool links)
    {
        var found = new List<string>();
        if (!Directory.Exists(folder))
        {
            return found;
        }
        var pending = new Stack<string>([folder]);
        var visited = new HashSet<string>(StringComparer.Ordinal) { folder };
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
                    var link = entry.LinkTarget is not null;
                    if ((link && !links) || (!hidden && entry.Name.StartsWith('.')))
                    {
                        continue;
                    }
                    var path = link ? WiderPermissions.RealPath(entry.FullName) : entry.FullName;
                    if (link && !IsInside(path))
                    {
                        found.Add(path);
                    }
                    if (IsSecretName(entry.Name) || (link && IsSecret(path)))
                    {
                        found.Add(path);
                    }
                    else if (entry.Name is not (".git" or "node_modules" or "bin" or "obj") && (link ? Directory.Exists(path) : entry is DirectoryInfo)
                        && visited.Add(path))
                    {
                        pending.Push(path);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The search cannot read it either.
            }
        }
        return found;
    }
}
