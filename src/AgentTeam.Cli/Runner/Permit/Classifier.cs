using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentTeam.Cli.Runner.Permit;

/// <summary>Who decides an action. <c>Allow</c>: the agent's own profile already does.</summary>
public enum ActionRoute { Allow, Lead, Human }

/// <summary>
/// The route of an action and why, on one line. <c>Category</c>: the escalation category, or `unclear`; null when neither
/// is the reason.
/// </summary>
public sealed record Classification(ActionRoute Route, string? Category, string Reason)
{
    /// <summary>A plain read of the worktree, or an action a rule of the human allows: Claude may do it without a question.</summary>
    public bool IsKnownRead { get; init; }
}

/// <summary>
/// Who decides what an agent wants to do (010, contracts/delegation.md §2). It reads the action, it does not run it, and it
/// is no sandbox: a script can do more than its name says. What it cannot read with certainty goes to the human.
/// </summary>
public sealed partial class Classifier
{
    public const string Unclear = "unclear";

    const string Push = "push", DeleteOutside = "delete-outside", Secrets = "secrets", Network = "network", Wider = DelegationSettings.WiderPermissions;
    const int MaxReason = 300;

    static readonly HashSet<string> ShellTools = new(StringComparer.Ordinal) { "Bash", "bash", "shell" };
    static readonly HashSet<string> UnreadTools = new(StringComparer.Ordinal) { "PowerShell", "powershell", "write_bash", "write_powershell" };
    static readonly HashSet<string> ReadTools = new(StringComparer.Ordinal) { "Read", "Grep", "Glob", "LS", "NotebookRead", "view", "read", "grep", "glob", "rg" };
    static readonly HashSet<string> SearchTools = new(StringComparer.Ordinal) { "Grep", "grep", "rg" };
    static readonly HashSet<string> WriteTools = new(StringComparer.Ordinal)
        { "Write", "Edit", "MultiEdit", "NotebookEdit", "create", "edit", "write", "str_replace", "str_replace_editor" };
    static readonly HashSet<string> WebTools = new(StringComparer.Ordinal) { "WebFetch", "WebSearch", "web_fetch", "web_search", "fetch", "url" };
    /// <summary>Claude's own tools whose long inputs are prose (or, for Monitor, a command that is read): they open no file named in them.</summary>
    static readonly HashSet<string> ProseTools = new(StringComparer.Ordinal)
    {
        "TodoWrite", "Task", "Agent", "TaskCreate", "TaskUpdate", "SendMessage", "Skill", "ToolSearch", "AskUserQuestion", "EnterPlanMode",
        "ExitPlanMode", "ScheduleWakeup", "CronCreate", "ReportFindings", "Monitor",
    };

    static readonly string[] PathFields = ["file_path", "path", "notebook_path", "fileName", "filePath"];

    [GeneratedRegex(@"^\*\*\* (?:(?:Add|Update|Delete) File|Move to): (?<path>.+?)\s*$", RegexOptions.Multiline)]
    private static partial Regex PatchFile();

    readonly AgentSpec _agent;
    readonly SensitivePaths _paths;
    readonly AllowCover _allowed;

    Classifier(AgentSpec agent)
    {
        _agent = agent;
        _paths = new SensitivePaths(WiderPermissions.RealPath(agent.Workdir));
        _allowed = new AllowCover(agent, _paths);
    }

    public static Classification Classify(AgentSpec agent, PermitRequest request) => new Classifier(agent).Run(request);

    /// <summary>It takes milliseconds, except for a wildcard over a huge tree.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    /// <summary>As <see cref="Classify"/>, within <see cref="Limit"/>: what takes longer, or fails, is unclear.</summary>
    public static async Task<Classification> ClassifyAsync(AgentSpec agent, PermitRequest request, CancellationToken ct)
    {
        try
        {
            return await Task.Run(() => Classify(agent, request), ct).WaitAsync(Limit, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new(ActionRoute.Human, Unclear, "the check of the action failed or took too long");
        }
    }

    /// <summary>A tool that must name what it acts on.</summary>
    public static bool NeedsInputs(string tool) =>
        ShellTools.Contains(tool) || UnreadTools.Contains(tool) || ReadTools.Contains(tool) || WriteTools.Contains(tool)
        || WebTools.Contains(tool) || tool == "apply_patch";

    /// <summary>
    /// A category (or `unclear`) and what matched it. <c>Unknown</c>: only something that is not in a list, named after any
    /// category, which says more.
    /// </summary>
    readonly record struct Finding(string Category, string What, bool Unknown = false);

    Classification Run(PermitRequest request)
    {
        var profileAllows = false;
        // An unclear action comes before every category; then the first category that is escalated for this agent.
        var reads = false;
        var findings = Findings(request, ref profileAllows, ref reads).Where(f => f.Category == Unclear || _agent.Delegation.Escalate.Contains(f.Category)).ToList();
        if (findings.Count > 0)
        {
            var first = findings.FindIndex(f => f.Category == Unclear && !f.Unknown) is >= 0 and var i ? findings[i]
                : findings.FindIndex(f => !f.Unknown) is >= 0 and var j ? findings[j] : findings[0];
            return new(ActionRoute.Human, first.Category, Line(first.Category == Unclear ? $"it cannot be read with certainty: {first.What}" : first.What));
        }
        if (profileAllows)
        {
            return new(ActionRoute.Allow, null, "an edit in the agent's folder, allowed by the profile edits") { IsKnownRead = reads };
        }
        if (_agent.Role == "lead")
        {
            return new(ActionRoute.Human, null, "the request comes from a lead") { IsKnownRead = reads };
        }
        return (_agent.Delegation.Lead
            ? new Classification(ActionRoute.Lead, null, "in no category that is always for the human")
            : new(ActionRoute.Human, null, "leads do not answer for this agent")) with { IsKnownRead = reads };
    }

    static string Line(string text)
    {
        var flat = AdapterText.Flatten(text);
        return flat.Length <= MaxReason ? flat : string.Concat(flat.AsSpan(0, MaxReason - 1), "…");
    }

    List<Finding> Findings(PermitRequest request, ref bool profileAllows, ref bool reads)
    {
        var tool = request.Tool;
        if (UnreadTools.Contains(tool))
        {
            reads = _allowed.Tool(tool, null);
            return reads ? [] : [new(Unclear, $"the tool {tool}")];
        }
        if (ShellTools.Contains(tool))
        {
            if (_allowed.AnyCommand)
            {
                reads = true;
                return [];
            }
            return Field(request, "command") is { } command ? Shell(command, request.Cwd, ref reads) : [new(Unclear, "no command")];
        }
        if (WebTools.Contains(tool))
        {
            reads = _allowed.Tool(tool, Field(request, "url"));
            return reads ? [] : [new(Network, $"the tool {tool}")];
        }
        if (tool == "apply_patch")
        {
            var files = request.Fields.SelectMany(f => PatchFile().Matches(f.Value)).Select(m => m.Groups["path"].Value).ToList();
            return files.Count == 0 ? [new(Unclear, "a patch without file names")] : Files(tool, true, files, request.Cwd, false, ref profileAllows, ref reads);
        }
        var writes = WriteTools.Contains(tool);
        if (writes || ReadTools.Contains(tool))
        {
            var files = PathFields.Select(f => Field(request, f)).OfType<string>().ToList();
            if (files.Count == 0 && (writes || Field(request, "pattern") is null))
            {
                return [new(Unclear, $"the tool {tool} without a file")];
            }
            if (tool is "Glob" or "glob" && Field(request, "pattern") is { } pattern)
            {
                files.Add(pattern);
            }
            if (Field(request, "glob") is { } filter)
            {
                files.Add(filter);
            }
            var found = Files(tool, writes, files, request.Cwd, !writes, ref profileAllows, ref reads);
            if (SearchTools.Contains(tool))
            {
                // As `grep -r`: a folder, or no path at all, reaches every file below it.
                var where = PathFields.Select(f => Field(request, f)).OfType<string>().FirstOrDefault() ?? ".";
                var folder = SensitivePaths.Resolve(where, request.Cwd);
                reads &= _paths.IsInside(folder) || _allowed.File(tool, false, folder);
                Search(found, folder, tool, hidden: true, links: false, file => _allowed.File(tool, false, file));
            }
            return found;
        }
        if (_allowed.Tool(tool, null))
        {
            reads = true;
            return [];
        }
        if (request.Fields.Count == 0)
        {
            return [new(Unclear, $"the tool {tool} without inputs")];
        }
        // An unknown tool: any short text in its inputs, at any depth, may be a path, and the tool may write. What Claude's own
        // tools (a list of tasks) do is left to Claude; another server's tool always asks.
        var other = new List<Finding>();
        var server = tool.StartsWith("mcp__", StringComparison.Ordinal);
        if (Field(request, "command") is { } line)
        {
            // Another tool that runs a command line (Claude's Monitor). Its other inputs count too.
            other.AddRange(Shell(line, request.Cwd, ref reads));
        }
        else
        {
            reads = true;
        }
        var apart = request.Fields.Any(f => f.Key == "command") && request.Fields.Any(f => f.Key == "args");
        foreach (var (inner, args) in request.Fields.Where(f => f.Key != "command").SelectMany(f => Commands(f.Value, 0)))
        {
            var plain = false;
            other.AddRange(Shell(inner, request.Cwd, ref plain));
            reads &= plain;
            apart |= args;
        }
        if (apart)
        {
            other.Add(new(Unclear, $"a command of {tool} with its arguments in another input"));
        }
        reads &= !server;
        foreach (var value in request.Fields.SelectMany(f => Texts(f.Value, 0)))
        {
            if (value.Length is > 0 and <= 1000 && !value.Contains('\0'))
            {
                var path = SensitivePaths.Resolve(value, request.Cwd);
                AddPath(other, path, $"{tool} {value}", writes: true, mayDelete: false);
                if (server && !_paths.IsInside(path))
                {
                    other.Add(new(Unclear, $"{tool} {value}, outside the worktree", Unknown: true));
                }
            }
            else if (value.Length > 0 && !ProseTools.Contains(tool))
            {
                other.Add(new(Unclear, $"an input of {tool} that is too long to check", Unknown: true));
            }
            // An address. Prose that only quotes one (a message, a task) is not fetched.
            if (HasUrl(value) && !value.Trim().Any(char.IsWhiteSpace))
            {
                other.Add(new(Network, $"{tool} {value}"));
            }
        }
        return other;
    }

    /// <summary>The texts of a value, names of properties included: itself, or those inside when it is JSON.</summary>
    static IEnumerable<string> Texts(string value, int depth)
    {
        if (depth > 32)
        {
            throw new InvalidOperationException("The input of the tool is too deep.");
        }
        if (value.AsSpan().TrimStart() is not (['{', ..] or ['[', ..]))
        {
            return [value];
        }
        try
        {
            using var json = JsonDocument.Parse(value);
            return Inside(json.RootElement, depth + 1);
        }
        catch (JsonException)
        {
            return [value];
        }
    }

    /// <summary>The values of the properties named `command` in a value that is JSON, at any depth, and whether `args` stands next to them.</summary>
    static List<(string Line, bool Args)> Commands(string value, int depth)
    {
        if (depth > 32)
        {
            throw new InvalidOperationException("The input of the tool is too deep.");
        }
        if (value.AsSpan().TrimStart() is not (['{', ..] or ['[', ..]))
        {
            return [];
        }
        try
        {
            using var json = JsonDocument.Parse(value);
            return Named(json.RootElement);
        }
        catch (JsonException)
        {
            return [];
        }

        List<(string, bool)> Named(JsonElement element) => element.ValueKind switch
        {
            JsonValueKind.Object => [.. element.EnumerateObject().SelectMany(p =>
                p.Name == "command" && p.Value.ToString() is var line && !string.IsNullOrWhiteSpace(line)
                    ? Named(p.Value).Prepend((line, element.TryGetProperty("args", out _))) : Named(p.Value))],
            JsonValueKind.Array => [.. element.EnumerateArray().SelectMany(Named)],
            JsonValueKind.String => Commands(element.GetString()!, depth + 1),
            _ => [],
        };
    }

    static List<string> Inside(JsonElement element, int depth) => element.ValueKind switch
    {
        JsonValueKind.Object => [.. element.EnumerateObject().SelectMany(p => Inside(p.Value, depth).Prepend(p.Name))],
        JsonValueKind.Array => [.. element.EnumerateArray().SelectMany(e => Inside(e, depth))],
        JsonValueKind.String => [.. Texts(element.GetString()!, depth)],
        _ => [],
    };

    List<Finding> Shell(string command, string cwd, ref bool reads)
    {
        var shell = new ShellClassifier(this, cwd);
        var found = shell.Run(command);
        reads = shell.OnlyReads;
        return found;
    }

    static bool HasUrl(string text) => text.Contains("://", StringComparison.Ordinal);

    /// <summary>A search below <paramref name="folder"/>; <paramref name="covered"/>: files a rule of the human lets it read.</summary>
    void Search(List<Finding> found, string folder, string what, bool hidden, bool links, Func<string, bool> covered)
    {
        if (_paths.SecretsIn(folder, hidden, links) is not { } secrets)
        {
            found.Add(new(Unclear, "a search in too many files"));
        }
        else if (secrets.FindAll(s => !covered(s)) is { Count: > 0 } reached)
        {
            found.Add(reached.Exists(_paths.IsSecret) ? new(Secrets, $"{what} (it reaches a credential file)")
                : new(Unclear, $"{what} (it follows a link out of the worktree)", Unknown: true));
        }
    }

    static string? Field(PermitRequest request, string name) =>
        request.Fields.FirstOrDefault(f => f.Key == name).Value is { } value && !string.IsNullOrWhiteSpace(value) ? value : null;

    List<Finding> Files(string tool, bool writes, List<string> files, string cwd, bool glob, ref bool profileAllows, ref bool reads)
    {
        var found = new List<Finding>();
        var inside = true;
        reads = true;
        foreach (var file in files)
        {
            if (file.Contains('\0') || _paths.Expand(file, glob, cwd) is not { } real)
            {
                found.Add(new(Unclear, $"the files of {tool} {file}"));
                continue;
            }
            foreach (var path in real)
            {
                inside &= _paths.IsInside(path);
                if (!_allowed.File(tool, writes, path))
                {
                    reads &= !writes && _paths.IsInside(path);
                    AddPath(found, path, $"{tool} {file}", writes, mayDelete: writes);
                }
            }
        }
        profileAllows = writes && inside && _agent.Permissions == PermissionProfile.Edits;
        return found;
    }

    void AddPath(List<Finding> found, string realPath, string what, bool writes, bool mayDelete)
    {
        if (_paths.IsSecret(realPath))
        {
            found.Add(new(Secrets, what));
        }
        if (writes && _paths.IsProtected(realPath))
        {
            found.Add(new(Wider, what));
        }
        if (mayDelete && !_paths.IsInside(realPath))
        {
            found.Add(new(DeleteOutside, what));
        }
    }
}
