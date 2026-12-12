namespace AgentTeam.Cli.Runner;

/// <summary>The permissions a runner was started with (state.json `grantedPermissions`), compared at the next up/restart.</summary>
public sealed record GrantedPermissions
{
    public PermissionProfile Permissions { get; init; } = PermissionProfile.Ask;
    public bool AcceptRisk { get; init; }
    public IReadOnlyList<string> Allow { get; init; } = [];
    public IReadOnlyList<string> Deny { get; init; } = [];
    public string? Model { get; init; }

    /// <summary>The CLI the runner started (claude, copilot): another CLI has other rules and defaults.</summary>
    public string? Cli { get; init; }

    /// <summary>Absolute working folder: `edits` accepts writes and every profile reads inside it.</summary>
    public string? Workdir { get; init; }

    public static GrantedPermissions From(AgentSpec agent) => new()
    {
        Cli = agent.Cli,
        Workdir = agent.Workdir,
        Permissions = agent.Permissions,
        AcceptRisk = agent.AcceptRisk,
        Allow = [.. agent.Allow],
        Deny = [.. agent.Deny],
        Model = agent.Model,
    };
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
    /// What up/restart check: no state.json = a first start (state lives outside the agents' folders); a state.json
    /// without grantedPermissions (deleted, edited, or older) is wider: nothing proves what was granted.
    /// </summary>
    public static IReadOnlyList<string> ForStart(RunnerState? state, AgentSpec agent) =>
        state is null ? []
        : state.GrantedPermissions is { } granted ? Changes(granted, agent)
        : [NotRecorded];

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
        return changes;
    }

    /// <summary>True when <paramref name="path"/> is <paramref name="granted"/> or below it (whole folder names, resolved).</summary>
    static bool SameOrInside(string path, string granted)
    {
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var p = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var g = Path.TrimEndingDirectorySeparator(Path.GetFullPath(granted));
        return string.Equals(p, g, comparison) || p.StartsWith(g + Path.DirectorySeparatorChar, comparison);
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
