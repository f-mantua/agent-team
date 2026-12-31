using System.Text.Json;
using System.Text.Json.Nodes;
using AgentTeam.Cli.Config;
using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Cli.Runner;

/// <summary>
/// `.team/agents.json` (specs/005 contracts/agents-file.md): the agents `team up` starts. Strict: unknown properties
/// and wrong types are errors (a typo must not be silent); every error names the file and the JSON path of the field.
/// </summary>
public static class AgentsFile
{
    public const string FileName = "agents.json";

    /// <summary>A valid file to start from, printed when the file is missing.</summary>
    public const string Example = """
        {
          "version": 1,
          "defaults": { "permissions": "ask", "maxTurnsPerHour": 20 },
          "agents": [
            { "name": "architect", "role": "lead", "cli": "claude" },
            { "name": "dev-1", "role": "dev", "cli": "claude" },
            { "name": "tester", "role": "tester", "cli": "copilot" }
          ]
        }
        """;

    private static readonly string[] RootProperties = ["version", "defaults", "agents"];
    private static readonly string[] DefaultsProperties = ["permissions", "maxTurnsPerHour", "permissionTimeoutMinutes", "turnTimeoutMinutes", "delegation"];
    private static readonly string[] AgentProperties =
    [
        "name", "role", "team", "cli", "model", "reasoningEffort", "workdir", "permissions", "allow", "deny", "acceptRisk",
        "usageLimits", "rotateAbove", "freshAfterIdleMinutes", "maxTurnsPerHour", "permissionTimeoutMinutes", "turnTimeoutMinutes",
        "delegation",
    ];

    // 010: an agent can turn a route on or off and add categories; everything else belongs to the project.
    private static readonly string[] ProjectDelegationProperties =
        ["lead", "autopilot", "leadTimeoutMinutes", "undoSeconds", "commands", "escalate", "categories"];
    private static readonly string[] AgentDelegationProperties = ["lead", "autopilot", "escalateAlso"];

    private static readonly Dictionary<string, PermissionProfile> Profiles = new()
    {
        ["ask"] = PermissionProfile.Ask,
        ["edits"] = PermissionProfile.Edits,
        ["readonly"] = PermissionProfile.ReadOnly,
        ["trusted"] = PermissionProfile.Trusted,
    };

    public static string PathIn(string projectRoot) => Path.Combine(projectRoot, ProjectConfig.DirectoryName, FileName);

    /// <summary>The agents of the file in <paramref name="projectRoot"/>, defaults applied; <c>validation_error</c> otherwise.</summary>
    public static IReadOnlyList<AgentSpec> Load(string projectRoot)
    {
        var path = PathIn(projectRoot);
        if (!File.Exists(path))
        {
            throw new CliException(ErrorCodes.ValidationError,
                $"No agents file: {path} is missing. Create it listing the agents to start, for example:\n{Example}",
                new JsonObject { ["file"] = path });
        }
        JsonNode? root;
        var reader = new Reader(path, Path.GetFullPath(projectRoot));
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
            // JsonObject would throw ArgumentException on a repeated key: report it as a field error instead.
            reader.RejectDuplicates(document.RootElement, "");
            root = JsonNode.Parse(document.RootElement.GetRawText());
        }
        catch (JsonException ex)
        {
            throw new CliException(ErrorCodes.ValidationError, $"Invalid agents file: {path} is not valid JSON ({ex.Message}).",
                new JsonObject { ["file"] = path });
        }
        return reader.Read(root);
    }

    /// <summary>
    /// 006: the agents of an already parsed document, validated like <see cref="Load"/> (the console checks a profile's
    /// entry and the file it is about to write). <paramref name="label"/> names the file in error messages.
    /// </summary>
    public static IReadOnlyList<AgentSpec> Parse(JsonNode root, string projectRoot, string label) =>
        new Reader(label, Path.GetFullPath(projectRoot)).Read(root);

    private sealed class Reader(string file, string projectRoot)
    {
        public IReadOnlyList<AgentSpec> Read(JsonNode? root)
        {
            if (root is not JsonObject obj)
            {
                throw new CliException(ErrorCodes.ValidationError, $"Invalid agents file: {file} must contain a JSON object.",
                    new JsonObject { ["file"] = file });
            }
            RejectUnknown(obj, RootProperties, "");

            if (Int(obj, "version", "version", null, null) is not 1)
            {
                throw Error("version", "must be 1.");
            }

            var defaults = ReadDefaults(obj["defaults"]);

            if (obj["agents"] is not JsonArray agents || agents.Count == 0)
            {
                throw Error("agents", "must be a non-empty array of agents.");
            }
            var names = new HashSet<string>();
            var result = new List<AgentSpec>(agents.Count);
            for (var i = 0; i < agents.Count; i++)
            {
                var spec = ReadAgent(agents[i], $"agents[{i}]", defaults);
                if (!names.Add(spec.Name))
                {
                    throw Error($"agents[{i}].name", $"'{spec.Name}' is listed twice.");
                }
                result.Add(spec);
            }
            return result;
        }

        private AgentSpec ReadDefaults(JsonNode? node)
        {
            var defaults = new AgentSpec { Name = "", Role = "", Cli = "", Workdir = projectRoot };
            if (node is null)
            {
                return defaults;
            }
            if (node is not JsonObject obj)
            {
                throw Error("defaults", "must be an object.");
            }
            RejectUnknown(obj, DefaultsProperties, "defaults");
            return defaults with
            {
                Permissions = Profile(obj, "defaults.permissions") ?? defaults.Permissions,
                MaxTurnsPerHour = Int(obj, "maxTurnsPerHour", "defaults.maxTurnsPerHour", 1, 600) ?? defaults.MaxTurnsPerHour,
                PermissionTimeoutMinutes = Int(obj, "permissionTimeoutMinutes", "defaults.permissionTimeoutMinutes", 1, 120)
                    ?? defaults.PermissionTimeoutMinutes,
                TurnTimeoutMinutes = Int(obj, "turnTimeoutMinutes", "defaults.turnTimeoutMinutes", 1, 720) ?? defaults.TurnTimeoutMinutes,
                Delegation = ProjectDelegation(obj["delegation"], "defaults.delegation"),
            };
        }

        private DelegationSettings ProjectDelegation(JsonNode? node, string at)
        {
            var off = new DelegationSettings();
            if (node is null)
            {
                return off;
            }
            if (node is not JsonObject obj)
            {
                throw Error(at, "must be an object.");
            }
            RejectUnknown(obj, ProjectDelegationProperties, at);
            var categories = Categories(obj["categories"], $"{at}.categories");
            var escalate = obj["escalate"] is null
                ? off.Escalate
                : CategoryNames(obj, "escalate", $"{at}.escalate", categories);
            return off with
            {
                Lead = Bool(obj, "lead", $"{at}.lead") ?? off.Lead,
                Autopilot = Bool(obj, "autopilot", $"{at}.autopilot") ?? off.Autopilot,
                LeadTimeoutMinutes = Int(obj, "leadTimeoutMinutes", $"{at}.leadTimeoutMinutes", 1, 60) ?? off.LeadTimeoutMinutes,
                UndoSeconds = Int(obj, "undoSeconds", $"{at}.undoSeconds", 10, 600) ?? off.UndoSeconds,
                Commands = Prefixes(obj, "commands", $"{at}.commands"),
                Categories = categories,
                Escalate = [.. escalate.Append(DelegationSettings.WiderPermissions).Distinct()],
            };
        }

        private DelegationSettings AgentDelegation(JsonNode? node, string at, DelegationSettings project, ProviderDescriptor provider)
        {
            var result = project;
            if (node is not null)
            {
                if (node is not JsonObject obj)
                {
                    throw Error(at, "must be an object.");
                }
                RejectUnknown(obj, AgentDelegationProperties, at);
                result = project with
                {
                    Lead = Bool(obj, "lead", $"{at}.lead") ?? project.Lead,
                    Autopilot = Bool(obj, "autopilot", $"{at}.autopilot") ?? project.Autopilot,
                    Escalate = [.. project.Escalate.Concat(CategoryNames(obj, "escalateAlso", $"{at}.escalateAlso", project.Categories)).Distinct()],
                };
            }
            if (!provider.CanAskPermission && (result.Lead || result.Autopilot))
            {
                throw Error(at, "codex cannot ask for permission during a turn, so lead and autopilot must be false for this agent.");
            }
            return result;
        }

        /// <summary>The project's own categories. The built-in names, and the server's word for an unreadable action, are taken.</summary>
        private Dictionary<string, IReadOnlyList<string>> Categories(JsonNode? node, string at)
        {
            var result = new Dictionary<string, IReadOnlyList<string>>();
            if (node is null)
            {
                return result;
            }
            if (node is not JsonObject obj)
            {
                throw Error(at, "must be an object: a list of command prefixes for each category.");
            }
            foreach (var (name, _) in obj)
            {
                var field = $"{at}.{name}";
                if (DelegationSettings.DefaultCategories.Contains(name) || name == "unclear")
                {
                    throw Error(field, $"'{name}' is a built-in name: choose another one.");
                }
                if (!Names.IsValidAgentSegment(name))
                {
                    throw Error(field, "is not a valid category name: use 1-63 lowercase letters, digits or '-'.");
                }
                var prefixes = Prefixes(obj, name, field);
                result[name] = prefixes.Length > 0 ? prefixes : throw Error(field, "must list at least one command prefix.");
            }
            return result;
        }

        private string[] CategoryNames(JsonObject obj, string key, string field, IReadOnlyDictionary<string, IReadOnlyList<string>> own)
        {
            var names = Strings(obj, key, field);
            for (var j = 0; j < names.Length; j++)
            {
                if (!DelegationSettings.DefaultCategories.Contains(names[j]) && !own.ContainsKey(names[j]))
                {
                    throw Error($"{field}[{j}]",
                        $"'{names[j]}' is not a category (known: {string.Join(", ", DelegationSettings.DefaultCategories.Concat(own.Keys))}).");
                }
            }
            return names;
        }

        /// <summary>
        /// Command prefixes, words separated by one space. They are compared word by word: anything the shell or a reader
        /// could take for more than plain words (wildcards, quotes, operators, variables) would never match, so it is refused.
        /// </summary>
        private string[] Prefixes(JsonObject obj, string key, string field)
        {
            var prefixes = Strings(obj, key, field);
            for (var j = 0; j < prefixes.Length; j++)
            {
                if (prefixes[j].Any(c => char.IsControl(c) || "*?[]{}()<>|&;$`'\"\\#!~".Contains(c)))
                {
                    throw Error($"{field}[{j}]", "must be plain words, such as 'dotnet test': no wildcards, quotes, variables or shell operators.");
                }
                prefixes[j] = string.Join(' ', prefixes[j].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            }
            return prefixes;
        }

        private AgentSpec ReadAgent(JsonNode? node, string at, AgentSpec defaults)
        {
            if (node is not JsonObject obj)
            {
                throw Error(at, "must be an object.");
            }
            RejectUnknown(obj, AgentProperties, at);

            var name = String(obj, "name", $"{at}.name") ?? throw Error($"{at}.name", "is required.");
            if (!Names.IsValidAgentSegment(name))
            {
                throw Error($"{at}.name", $"'{name}' is not a valid agent name: use 1-63 lowercase letters, digits or '-'.");
            }
            if (Names.IsReserved(name))
            {
                throw Error($"{at}.name", $"'{name}' is a reserved name.");
            }

            var role = String(obj, "role", $"{at}.role") ?? throw Error($"{at}.role", "is required.");
            Check($"{at}.role", () => Names.ValidateRole(role));

            var team = String(obj, "team", $"{at}.team") ?? Names.DefaultTeam;
            Check($"{at}.team", () => Names.ValidateTeam(team));

            var cli = String(obj, "cli", $"{at}.cli") ?? throw Error($"{at}.cli", "is required: claude, copilot or codex.");
            if (Adapters.Find(cli)?.Descriptor is not { } provider)
            {
                throw Error($"{at}.cli", $"'{cli}' is not supported: use claude, copilot or codex.");
            }

            var model = String(obj, "model", $"{at}.model");

            var effort = String(obj, "reasoningEffort", $"{at}.reasoningEffort");
            if (effort is not null)
            {
                if (!provider.SupportsReasoningEffort)
                {
                    throw Error($"{at}.reasoningEffort", $"is only supported by the codex CLI, not {cli}.");
                }
                if (effort.Length == 0 || !effort.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-'))
                {
                    throw Error($"{at}.reasoningEffort", "must be a level such as low, medium or high.");
                }
            }

            var workdir = projectRoot;
            if (String(obj, "workdir", $"{at}.workdir") is { } relative)
            {
                // The folder the CLI really works in: links resolved before '..', as the OS does (PR #14 item 7);
                // GetFullPath would fold 'out/..' back into the project even when out leads elsewhere.
                workdir = WiderPermissions.RealPath(Path.Combine(projectRoot, relative));
                if (!Directory.Exists(workdir))
                {
                    throw Error($"{at}.workdir", $"folder '{workdir}' does not exist.");
                }
            }

            var permissions = Profile(obj, $"{at}.permissions") ?? defaults.Permissions;
            var acceptRisk = Bool(obj, "acceptRisk", $"{at}.acceptRisk") ?? false;
            if (permissions == PermissionProfile.Trusted && !acceptRisk)
            {
                throw Error($"{at}.acceptRisk",
                    "must be true with the trusted profile: the agent runs every command without asking.");
            }

            UsageLimits? limits = null;
            if (obj["usageLimits"] is { } raw)
            {
                if (raw is not JsonObject fields) throw Error($"{at}.usageLimits", "must be an object.");
                RejectUnknown(fields, ["tokensPerHour", "tokensPerDay", "usdPerHour", "usdPerDay"], $"{at}.usageLimits");
                try
                {
                    limits = fields.Deserialize<UsageLimits>(TeamJson.Options);
                    AgentTeam.Core.Services.UsageService.ValidateLimits(limits, cli);
                }
                catch (Exception ex) when (ex is TeamException or JsonException)
                {
                    throw Error($"{at}.usageLimits", ex.Message);
                }
            }

            return new AgentSpec
            {
                FreshAfterIdleMinutes = Int(obj, "freshAfterIdleMinutes", $"{at}.freshAfterIdleMinutes", 1, int.MaxValue),
                RotateAbove = Int(obj, "rotateAbove", $"{at}.rotateAbove", 1, int.MaxValue),
                UsageLimits = limits,
                Name = name,
                Role = role,
                Team = team,
                Cli = cli,
                Model = model,
                ReasoningEffort = effort,
                Workdir = workdir,
                Permissions = permissions,
                Allow = Strings(obj, "allow", $"{at}.allow"),
                Deny = Strings(obj, "deny", $"{at}.deny"),
                AcceptRisk = acceptRisk,
                MaxTurnsPerHour = Int(obj, "maxTurnsPerHour", $"{at}.maxTurnsPerHour", 1, 600) ?? defaults.MaxTurnsPerHour,
                PermissionTimeoutMinutes = Int(obj, "permissionTimeoutMinutes", $"{at}.permissionTimeoutMinutes", 1, 120)
                    ?? defaults.PermissionTimeoutMinutes,
                TurnTimeoutMinutes = Int(obj, "turnTimeoutMinutes", $"{at}.turnTimeoutMinutes", 1, 720) ?? defaults.TurnTimeoutMinutes,
                Delegation = AgentDelegation(obj["delegation"], $"{at}.delegation", defaults.Delegation, provider),
            };
        }

        public void RejectDuplicates(JsonElement element, string at)
        {
            if (element.ValueKind == JsonValueKind.Array)
            {
                var i = 0;
                foreach (var item in element.EnumerateArray())
                {
                    RejectDuplicates(item, $"{at}[{i++}]");
                }
            }
            else if (element.ValueKind == JsonValueKind.Object)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in element.EnumerateObject())
                {
                    var field = at.Length == 0 ? property.Name : $"{at}.{property.Name}";
                    if (!seen.Add(property.Name))
                    {
                        throw Error(field, "is repeated: write each property once.");
                    }
                    RejectDuplicates(property.Value, field);
                }
            }
        }

        private void RejectUnknown(JsonObject obj, string[] known, string at)
        {
            foreach (var (key, _) in obj)
            {
                if (!known.Contains(key))
                {
                    var field = at.Length == 0 ? key : $"{at}.{key}";
                    throw Error(field, $"unknown property (known: {string.Join(", ", known)}).");
                }
            }
        }

        /// <summary>A non-empty string, or null when the property is absent.</summary>
        private string? String(JsonObject obj, string key, string field)
        {
            if (!obj.TryGetPropertyValue(key, out var node) || node is null)
            {
                return null;
            }
            if (node is not JsonValue value || !value.TryGetValue<string>(out var text))
            {
                throw Error(field, "must be a string.");
            }
            return string.IsNullOrWhiteSpace(text) ? throw Error(field, "must not be empty.") : text;
        }

        private int? Int(JsonObject obj, string key, string field, int? min, int? max)
        {
            if (!obj.TryGetPropertyValue(key, out var node) || node is null)
            {
                return null;
            }
            if (node is not JsonValue value || value.GetValueKind() != JsonValueKind.Number || !value.TryGetValue<int>(out var number))
            {
                throw Error(field, min is null ? "must be an integer." : $"must be an integer from {min} to {max}.");
            }
            if (number < min || number > max)
            {
                throw Error(field, $"must be from {min} to {max}.");
            }
            return number;
        }

        private bool? Bool(JsonObject obj, string key, string field)
        {
            if (!obj.TryGetPropertyValue(key, out var node) || node is null)
            {
                return null;
            }
            return node is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : throw Error(field, "must be true or false.");
        }

        private PermissionProfile? Profile(JsonObject obj, string field)
        {
            var text = String(obj, "permissions", field);
            if (text is null)
            {
                return null;
            }
            return Profiles.TryGetValue(text, out var profile)
                ? profile
                : throw Error(field, $"'{text}' is not a profile: use {string.Join(", ", Profiles.Keys)}.");
        }

        private string[] Strings(JsonObject obj, string key, string field)
        {
            if (!obj.TryGetPropertyValue(key, out var node) || node is null)
            {
                return [];
            }
            if (node is not JsonArray array)
            {
                throw Error(field, "must be an array of strings.");
            }
            var result = new string[array.Count];
            for (var j = 0; j < array.Count; j++)
            {
                result[j] = array[j] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text)
                    ? text
                    : throw Error($"{field}[{j}]", "must be a non-empty string.");
            }
            return result;
        }

        /// <summary>Turns a domain validation error (Names) into one on <paramref name="field"/> of this file.</summary>
        private void Check(string field, Action validate)
        {
            try
            {
                validate();
            }
            catch (TeamException ex)
            {
                throw Error(field, ex.Message);
            }
        }

        private CliException Error(string field, string message) =>
            new(ErrorCodes.ValidationError, $"Invalid agents file {file}: {field}: {message}",
                new JsonObject { ["field"] = field, ["file"] = file });
    }
}
