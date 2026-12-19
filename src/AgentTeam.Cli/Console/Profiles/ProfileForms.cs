using System.Globalization;
using System.Text;
using AgentTeam.Cli.Console.Views.Dialogs;

namespace AgentTeam.Cli.Console.Profiles;

/// <summary>The text behind the add-agent and profile dialogs (no terminal needed to test it).</summary>
public static class ProfileForms
{
    /// <summary>The agent's default folder: beside the project, named after it and the agent.</summary>
    public static string DefaultFolder(string projectFolder, string agentName)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectFolder));
        return Path.Combine(Path.GetDirectoryName(root) ?? root, $"{Path.GetFileName(root)}-{agentName}");
    }

    /// <summary>What the confirmation shows: role, CLI, model, permissions, allow/deny, limits, folder, branch, starting prompt.</summary>
    public static string Summary(AgentProfile profile, string agentName, string folder, string baseRef)
    {
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"Add agent {agentName} from profile {profile.Name}");
        text.AppendLine(CultureInfo.InvariantCulture, $"  role {profile.Role} · cli {profile.Cli} · model {profile.Model ?? "(default)"}");
        text.AppendLine(CultureInfo.InvariantCulture,
            $"  permissions {profile.Permissions}{(profile.AcceptRisk ? " · acceptRisk" : "")}");
        text.AppendLine(CultureInfo.InvariantCulture, $"  allow {(profile.Allow.Count == 0 ? "(none)" : string.Join(", ", profile.Allow))}");
        text.AppendLine(CultureInfo.InvariantCulture, $"  deny {(profile.Deny.Count == 0 ? "(none)" : string.Join(", ", profile.Deny))}");
        text.AppendLine(CultureInfo.InvariantCulture,
            $"  limits {Limit(profile.MaxTurnsPerHour)} turns/h · permission timeout {Limit(profile.PermissionTimeoutMinutes)} min · turn timeout {Limit(profile.TurnTimeoutMinutes)} min");
        text.AppendLine(CultureInfo.InvariantCulture, $"  folder {folder}");
        text.AppendLine(CultureInfo.InvariantCulture, $"  branch agent/{agentName} from {baseRef}");
        text.Append(CultureInfo.InvariantCulture, $"  starting prompt: {Console.ConsoleText.SafeOneLine(profile.StartingPrompt)}");
        return text.ToString();
    }

    private static string Limit(int? value) => value is { } v ? v.ToString(CultureInfo.InvariantCulture) : "default";

    public static readonly IReadOnlyList<FormField> CustomFields =
    [
        new("name", "Name", Required: true),
        new("description", "Description"),
        new("role", "Role", Required: true),
        new("cli", "CLI", Required: true, Initial: "claude"),
        new("model", "Model"),
        new("permissions", "Permissions", Required: true, Initial: "ask"),
        new("allow", "Allow (a, b)"),
        new("deny", "Deny (a, b)"),
        new("acceptRisk", "Accept risk", Initial: "no"),
        new("maxTurns", "Turns per hour"),
        new("prompt", "Starting prompt", Required: true),
    ];

    /// <summary>The profile a custom-profile form describes, or why it cannot be one.</summary>
    public static (AgentProfile? Profile, string? Error) FromForm(IReadOnlyDictionary<string, string> values)
    {
        int? turns = null;
        if (values["maxTurns"].Length > 0)
        {
            if (!int.TryParse(values["maxTurns"], NumberStyles.None, CultureInfo.InvariantCulture, out var n))
            {
                return (null, "Turns per hour must be a whole number.");
            }
            turns = n;
        }
        var risk = values["acceptRisk"].ToLowerInvariant();
        if (risk is not ("" or "no" or "yes" or "true" or "false"))
        {
            return (null, "Accept risk must be yes or no.");
        }
        var profile = new AgentProfile
        {
            Name = values["name"],
            Description = values["description"],
            Role = values["role"],
            Cli = values["cli"],
            Model = values["model"].Length == 0 ? null : values["model"],
            Permissions = values["permissions"],
            Allow = List(values["allow"]),
            Deny = List(values["deny"]),
            AcceptRisk = risk is "yes" or "true",
            MaxTurnsPerHour = turns,
            StartingPrompt = values["prompt"],
        };
        return profile.Validate() is [var first, ..] ? (null, first) : (profile, null);
    }

    private static string[] List(string text) =>
        [.. text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
}
