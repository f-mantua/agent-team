namespace AgentTeam.Cli.Runner;

/// <summary>T-17: GrantedPermissions moved to AgentTeam.Runner; building it from an agent needs the CLI's RealPath.</summary>
public static class GrantedPermissionsExtensions
{
    extension(GrantedPermissions)
    {
        /// <summary>What a runner records as granted when it starts <paramref name="agent"/> (workdir with links resolved).</summary>
        public static GrantedPermissions From(AgentSpec agent) => new()
        {
            FreshAfterIdleMinutes = agent.FreshAfterIdleMinutes,
            RotateAbove = agent.RotateAbove,
            UsageLimits = agent.UsageLimits,
            Cli = agent.Cli,
            Workdir = WiderPermissions.RealPath(agent.Workdir),
            Permissions = agent.Permissions,
            AcceptRisk = agent.AcceptRisk,
            Allow = [.. agent.Allow],
            Deny = [.. agent.Deny],
            Model = agent.Model,
            Delegation = agent.Delegation,
        };
    }
}

/// <summary>
/// T-9 (T090b, human decision): an agent that edits .team/agents.json must not silently gain permissions. Wider =
/// a higher profile (readonly &lt; ask &lt; edits &lt; trusted), acceptRisk false → true, a new allow rule, a removed deny rule,
/// another CLI, a workdir that is not the granted one or inside it.
/// </summary>
public static class WiderPermissions
{
    public const string NotRecorded = "permissions of the last start not recorded";

    /// <summary>
    /// What up/restart check: no state.json = a first start, compared with the defaults (HOTFIX-005: agents.json is
    /// writable by the agents, so a new entry is no less suspect); a state.json without grantedPermissions (deleted,
    /// edited, or older) is wider: nothing proves what was granted.
    /// </summary>
    public static IReadOnlyList<string> ForStart(RunnerState? state, string projectRoot, AgentSpec agent) =>
        state is null ? FirstStart(projectRoot, agent)
        : state.GrantedPermissions is { } granted ? Changes(granted, agent)
        : [NotRecorded,
            .. agent.FreshAfterIdleMinutes == null ? [] : (string[])[$"usage limits: fresh after {agent.FreshAfterIdleMinutes} min idle"],
            .. agent.UsageLimits is null && agent.RotateAbove == null ? [] : (string[])[$"usage limits: {agent.UsageLimits}, rotate above {agent.RotateAbove}"],
            .. DelegationChanges(new(), agent.Delegation)];

    /// <summary>
    /// What a new agent gets beyond the defaults (ask or narrower, nothing allowed, no acceptRisk, workdir inside the
    /// project), one line each; deny rules only narrow. Empty when nothing.
    /// </summary>
    public static IReadOnlyList<string> FirstStart(string projectRoot, AgentSpec agent)
    {
        var lines = new List<string>();
        if (Rank(agent.Permissions) > Rank(PermissionProfile.Ask))
        {
            lines.Add($"first start: permissions {Name(agent.Permissions)}");
        }
        if (agent.AcceptRisk)
        {
            lines.Add("first start: acceptRisk true");
        }
        if (!IsInside(agent.Workdir, projectRoot) && !InWorktreeOfSameRepository(agent.Workdir, projectRoot))
        {
            lines.Add($"first start: workdir {AdapterText.OneLine(agent.Workdir)} (outside the project)");
        }
        lines.AddRange(agent.Allow.Distinct(StringComparer.Ordinal).Select(r => $"first start: allow {AdapterText.OneLine(r)}"));
        if (agent.UsageLimits != null) lines.Add($"usage limits: {agent.UsageLimits}");
        if (agent.FreshAfterIdleMinutes != null) lines.Add($"usage limits: fresh after {agent.FreshAfterIdleMinutes} min idle");
        if (agent.RotateAbove != null) lines.Add($"usage limits: rotate above {agent.RotateAbove}");
        lines.AddRange(DelegationChanges(new(), agent.Delegation).Select(l => $"first start: {l}"));
        return lines;
    }

    /// <summary>
    /// 010 FR-026: what gives the agent, or its leads, more freedom than <paramref name="granted"/>. Compared also while the
    /// routes are off: a later "lead off -> on" must not hide a category removed before it.
    /// </summary>
    static IEnumerable<string> DelegationChanges(DelegationSettings granted, DelegationSettings now)
    {
        if (now.Lead && !granted.Lead)
        {
            yield return "delegation: lead off -> on";
        }
        if (now.Autopilot && !granted.Autopilot)
        {
            yield return "delegation: autopilot off -> on (not a sandbox: what a build or a test runs is not checked)";
        }
        if (now.UndoSeconds < granted.UndoSeconds)
        {
            yield return $"delegation: undo window {granted.UndoSeconds} s -> {now.UndoSeconds} s";
        }
        foreach (var command in now.Commands.Except(granted.Commands, StringComparer.Ordinal))
        {
            yield return $"delegation: autopilot command + {AdapterText.OneLine(command)}";
        }
        foreach (var category in granted.Escalate.Distinct(StringComparer.Ordinal))
        {
            if (!now.Escalate.Contains(category, StringComparer.Ordinal))
            {
                yield return $"delegation: no longer always for the human: {AdapterText.OneLine(category)}";
                continue;
            }
            foreach (var prefix in granted.Categories.GetValueOrDefault(category, []).Except(now.Categories.GetValueOrDefault(category, []), StringComparer.Ordinal))
            {
                yield return $"delegation: category {AdapterText.OneLine(category)} - {AdapterText.OneLine(prefix)}";
            }
        }
    }

    /// <summary>
    /// What an approval binds to (round 2 of the 006 review): a hash of everything that decides what the agent may do (CLI,
    /// model, the workdir with links resolved, profile, acceptRisk, rules, limits) and of the lines the human was shown.
    /// `up`/`restart --approved` accept a start only when the agent they load hashes to it.
    /// </summary>
    public static string Fingerprint(AgentSpec agent, IReadOnlyList<string> changes)
    {
        var text = System.Text.Json.JsonSerializer.Serialize(new object?[]
        {
            agent.Name, agent.Role, agent.Team, agent.Cli, agent.Model, RealPath(agent.Workdir), Name(agent.Permissions), agent.AcceptRisk,
            agent.Allow, agent.Deny, agent.UsageLimits, agent.RotateAbove, agent.FreshAfterIdleMinutes, agent.MaxTurnsPerHour, agent.PermissionTimeoutMinutes, agent.TurnTimeoutMinutes, agent.Delegation, changes,
        });
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>One line per widening, in a stable order; empty when nothing got wider or on a first start (no granted).</summary>
    public static IReadOnlyList<string> Changes(GrantedPermissions? granted, AgentSpec agent)
    {
        if (granted is null)
        {
            return [];
        }
        var changes = new List<string>();
        if (Rank(agent.Permissions) > Rank(granted.Permissions))
        {
            changes.Add($"permissions {Name(granted.Permissions)} -> {Name(agent.Permissions)}");
        }
        if (agent.AcceptRisk && !granted.AcceptRisk)
        {
            changes.Add("acceptRisk false -> true");
        }
        if (!string.Equals(granted.Cli, agent.Cli, StringComparison.Ordinal))
        {
            changes.Add($"cli {granted.Cli ?? "(not recorded)"} -> {agent.Cli}");
        }
        if (granted.Workdir is null || !SameOrInside(agent.Workdir, granted.Workdir))
        {
            changes.Add($"workdir {AdapterText.OneLine(granted.Workdir ?? "(not recorded)")} -> {AdapterText.OneLine(agent.Workdir)}");
        }
        changes.AddRange(agent.Allow.Distinct(StringComparer.Ordinal).Where(r => !granted.Allow.Contains(r, StringComparer.Ordinal))
            .Select(r => $"allow + {AdapterText.OneLine(r)}"));
        changes.AddRange(granted.Deny.Distinct(StringComparer.Ordinal).Where(r => !agent.Deny.Contains(r, StringComparer.Ordinal))
            .Select(r => $"deny - {AdapterText.OneLine(r)}"));
        if (agent.UsageLimits != granted.UsageLimits)
            changes.Add($"usage limits: {granted.UsageLimits?.ToString() ?? "none"} -> {agent.UsageLimits?.ToString() ?? "none"}");
        if (agent.FreshAfterIdleMinutes != granted.FreshAfterIdleMinutes)
            changes.Add($"usage limits: fresh after idle (minutes) {granted.FreshAfterIdleMinutes?.ToString() ?? "off"} -> {agent.FreshAfterIdleMinutes?.ToString() ?? "off"}");
        if (agent.RotateAbove != granted.RotateAbove)
            changes.Add($"usage limits: rotation {granted.RotateAbove?.ToString() ?? "off"} -> {agent.RotateAbove?.ToString() ?? "off"}");
        changes.AddRange(DelegationChanges(granted.Delegation, agent.Delegation));
        return changes;
    }

    /// <summary>
    /// True when <paramref name="path"/> is <paramref name="granted"/> or below it: whole folder names. The new path is
    /// resolved with every link in it (a link inside the workdir can lead anywhere, T-9 QA); the granted one is the
    /// snapshot recorded at start, compared as stored: resolving it again would follow a link that replaced it later
    /// (PR #14). Case counts except on Windows: macOS volumes can be case-sensitive.
    /// </summary>
    /// <summary>
    /// PR #15 review 5: <paramref name="workdir"/> is inside a git worktree (or the main checkout) of the repository that
    /// holds <paramref name="projectRoot"/>, read from the .git files as `git worktree list` does. A linked worktree
    /// counts only if the repository's back-link (`.git/worktrees/&lt;name&gt;/gitdir`) names that very folder, so a
    /// .git file copied elsewhere does not.
    /// </summary>
    public static bool InWorktreeOfSameRepository(string workdir, string projectRoot) =>
        GitCheckout(projectRoot) is { } project && GitCheckout(workdir) is { } work
        && string.Equals(project.Common, work.Common, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>
    /// Whether git takes this folder for a repository: a HEAD that names a branch or a commit, `objects` and `refs`. It passes
    /// over any other `.git` folder and looks above, so that one says nothing (T-82: an empty /tmp/.git).
    /// </summary>
    internal static bool IsRepository(string folder)
    {
        if (!Directory.Exists(Path.Combine(folder, "objects")) || !Directory.Exists(Path.Combine(folder, "refs")) || !File.Exists(Path.Combine(folder, "HEAD")))
        {
            return false;
        }
        var head = File.ReadAllText(Path.Combine(folder, "HEAD")).TrimEnd();
        return head.StartsWith("ref:", StringComparison.Ordinal) ? head[4..].TrimStart().StartsWith("refs/", StringComparison.Ordinal)
            : head.Length is 40 or 64 && head.All(char.IsAsciiHexDigit);
    }

    /// <summary>The folder that a `.git` file names, as it is written there; null when the file says something else.</summary>
    internal static string? LinkedGitFolder(string dotGitFile) =>
        File.ReadAllText(dotGitFile).Trim() is var line && line.StartsWith("gitdir:", StringComparison.Ordinal) ? line["gitdir:".Length..].Trim() : null;

    /// <summary>The checkout holding <paramref name="path"/>: its root and the repository's common git folder; null if none or forged.</summary>
    static (string Root, string Common)? GitCheckout(string path)
    {
        try
        {
            for (var dir = RealPath(path); !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
            {
                var dotGit = Path.Combine(dir, ".git");
                // A symlink borrows another checkout's metadata, including its worktree backlink.
                if (new FileInfo(dotGit).LinkTarget is not null) return null;
                if (IsRepository(dotGit))
                {
                    return (dir, RealPath(dotGit));
                }
                if (!File.Exists(dotGit))
                {
                    continue;
                }
                if (LinkedGitFolder(dotGit) is not { } linked)
                {
                    return null;
                }
                var gitDir = RealPath(Relative(dir, linked));
                var back = Path.Combine(gitDir, "gitdir");
                if (!File.Exists(back) || !string.Equals(RealPath(Relative(gitDir, File.ReadAllText(back).Trim())), RealPath(dotGit),
                        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                {
                    return null;
                }
                var commonFile = Path.Combine(gitDir, "commondir");
                var common = RealPath(Relative(gitDir, File.Exists(commonFile) ? File.ReadAllText(commonFile).Trim() : "."));
                return IsRepository(common) ? (dir, common) : null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
        return null;
    }

    static string Relative(string folder, string path) => Path.IsPathFullyQualified(path) ? path : Path.Combine(folder, path);

    static bool SameOrInside(string path, string granted)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var p = RealPath(path);
        var g = Path.TrimEndingDirectorySeparator(granted);
        // A root keeps its separator ("/", "C:\\"): the prefix reuses it instead of doubling it (PR #14).
        var prefix = Path.EndsInDirectorySeparator(g) ? g : g + Path.DirectorySeparatorChar;
        return string.Equals(p, g, comparison) || p.StartsWith(prefix, comparison);
    }

    /// <summary>Whether <paramref name="path"/> is <paramref name="folder"/> or inside it, both with every link resolved.</summary>
    public static bool IsInside(string path, string folder) => SameOrInside(path, RealPath(folder));

    /// <summary>
    /// Absolute path with every link resolved, component by component (like realpath); the part that does not exist
    /// yet is kept as written. A link that cannot be resolved (loop, no access) is kept as is. `..` is applied to the
    /// folder reached so far, links already resolved, as the operating system does (no GetFullPath collapse first).
    /// </summary>
    public static string RealPath(string path) =>
        Path.TrimEndingDirectorySeparator(Resolve(Path.IsPathFullyQualified(path) ? path : Path.Combine(Environment.CurrentDirectory, path), 0));

    static string Resolve(string full, int depth)
    {
        var root = Path.GetPathRoot(full)!;
        var current = root;
        var parts = full[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            current = part switch
            {
                "." => current,
                ".." => Path.GetDirectoryName(current) ?? current,
                _ => Path.Combine(current, part),
            };
            string? target = null;
            try
            {
                target = new FileInfo(current).LinkTarget;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
            if (target is not null && depth < 40)
            {
                // A relative target is relative to the link's folder; the target can itself go through links.
                current = Resolve(Path.Combine(Path.GetDirectoryName(current) ?? root, target), depth + 1);
            }
        }
        return current;
    }

    static int Rank(PermissionProfile profile) => profile switch
    {
        PermissionProfile.ReadOnly => 0,
        PermissionProfile.Ask => 1,
        PermissionProfile.Edits => 2,
        _ => 3,
    };

    static string Name(PermissionProfile profile) => profile.ToString().ToLowerInvariant();
}
