using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using AgentTeam.Cli.Runner;
using AgentTeam.Core.Domain;

namespace AgentTeam.Cli.Console.Profiles;

/// <summary>
/// A template for a new agent (006 data-model.md `Agent profile`, contracts/profiles.md): what `agents.json` needs
/// (role, CLI, model, permissions, rules, limits) plus a description and the starting prompt sent once it runs.
/// </summary>
public sealed record AgentProfile
{
    public const int MaxDescription = 200;
    public const int MaxPromptBytes = 8 * 1024;

    public required string Name { get; init; }

    /// <summary>True for the profiles of the embedded resource: read-only, their names reserved.</summary>
    [JsonIgnore]
    public bool BuiltIn { get; init; }

    public string Description { get; init; } = "";
    public required string Role { get; init; }
    public string Cli { get; init; } = "claude";
    public string? Model { get; init; }

    /// <summary>ask, edits, readonly or trusted (as in agents.json).</summary>
    public string Permissions { get; init; } = "ask";

    public IReadOnlyList<string> Allow { get; init; } = [];
    public IReadOnlyList<string> Deny { get; init; } = [];
    public bool AcceptRisk { get; init; }
    public int? MaxTurnsPerHour { get; init; }
    public int? PermissionTimeoutMinutes { get; init; }
    public int? TurnTimeoutMinutes { get; init; }
    public string StartingPrompt { get; init; } = "";

    /// <summary>Whether the profile gives the agent more than `ask`: the add-agent dialog then needs an explicit grant (FR-015).</summary>
    [JsonIgnore]
    public bool NeedsGrant => Permissions is "edits" or "trusted";

    /// <summary>The `agents.json` entry for <paramref name="agentName"/>; <paramref name="workdir"/> is relative to the project root.</summary>
    public JsonObject ToAgentEntry(string agentName, string? workdir)
    {
        var entry = new JsonObject { ["name"] = agentName, ["role"] = Role, ["cli"] = Cli };
        if (Model is not null)
        {
            entry["model"] = Model;
        }
        if (workdir is not null)
        {
            entry["workdir"] = workdir;
        }
        entry["permissions"] = Permissions;
        if (Allow.Count > 0)
        {
            entry["allow"] = new JsonArray([.. Allow.Select(a => (JsonNode)JsonValue.Create(a)!)]);
        }
        if (Deny.Count > 0)
        {
            entry["deny"] = new JsonArray([.. Deny.Select(d => (JsonNode)JsonValue.Create(d)!)]);
        }
        if (AcceptRisk)
        {
            entry["acceptRisk"] = true;
        }
        SetNumber(entry, "maxTurnsPerHour", MaxTurnsPerHour);
        SetNumber(entry, "permissionTimeoutMinutes", PermissionTimeoutMinutes);
        SetNumber(entry, "turnTimeoutMinutes", TurnTimeoutMinutes);
        return entry;
    }

    /// <summary>
    /// What is wrong with the profile, one line each (empty when valid): the name, description and prompt rules of the
    /// contract, then every agents.json rule on the entry it makes (same code as `team up`).
    /// </summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        // A profile's name is not an agent's name ("lead" is a profile and a reserved agent name): same shape only.
        if (!Names.IsValidAgentSegment(Name))
        {
            errors.Add($"name '{Name}': use 1-63 lowercase letters, digits or '-'.");
        }
        if (Description.Length > MaxDescription)
        {
            errors.Add($"description of '{Name}' is longer than {MaxDescription} characters.");
        }
        var promptBytes = Encoding.UTF8.GetByteCount(StartingPrompt);
        if (string.IsNullOrWhiteSpace(StartingPrompt) || promptBytes > MaxPromptBytes)
        {
            errors.Add($"startingPrompt of '{Name}' must be 1 to {MaxPromptBytes} bytes.");
        }
        try
        {
            var document = new JsonObject { ["version"] = 1, ["agents"] = new JsonArray(ToAgentEntry("profile-check", null)) };
            AgentsFile.Parse(document, Path.GetTempPath(), $"profile '{Name}'");
        }
        catch (CliException ex)
        {
            errors.Add(ex.Message);
        }
        return errors;
    }

    private static void SetNumber(JsonObject entry, string key, int? value)
    {
        if (value is { } number)
        {
            entry[key] = number;
        }
    }
}
