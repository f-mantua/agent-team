namespace AgentTeam.Cli.Runner;

/// <summary>The permissions a runner was started with (state.json `grantedPermissions`), compared at the next up/restart.</summary>
public sealed record GrantedPermissions
{
    public PermissionProfile Permissions { get; init; } = PermissionProfile.Ask;
    public bool AcceptRisk { get; init; }
    public IReadOnlyList<string> Allow { get; init; } = [];
    public IReadOnlyList<string> Deny { get; init; } = [];
    public string? Model { get; init; }

    public static GrantedPermissions From(AgentSpec agent) => new()
    {
        Permissions = agent.Permissions,
        AcceptRisk = agent.AcceptRisk,
        Allow = [.. agent.Allow],
        Deny = [.. agent.Deny],
        Model = agent.Model,
    };
}

/// <summary>
/// T-9 (T090b, human decision): an agent that edits .team/agents.json must not silently gain permissions. Wider =
/// a higher profile (readonly &lt; ask &lt; edits &lt; trusted), acceptRisk false → true, a new allow rule, a removed deny rule.
/// </summary>
public static class WiderPermissions
{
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
        changes.AddRange(agent.Allow.Distinct(StringComparer.Ordinal).Where(r => !granted.Allow.Contains(r, StringComparer.Ordinal))
            .Select(r => $"allow + {AdapterText.OneLine(r)}"));
        changes.AddRange(granted.Deny.Distinct(StringComparer.Ordinal).Where(r => !agent.Deny.Contains(r, StringComparer.Ordinal))
            .Select(r => $"deny - {AdapterText.OneLine(r)}"));
        return changes;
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
