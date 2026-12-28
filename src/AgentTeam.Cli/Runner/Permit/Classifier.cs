using System.Text.RegularExpressions;

namespace AgentTeam.Cli.Runner.Permit;

/// <summary>Who decides an action. <c>Allow</c>: the agent's own profile already does.</summary>
public enum ActionRoute { Allow, Lead, Human }

/// <summary>
/// The route of an action and why, on one line. <c>Category</c>: the escalation category, or `unclear`; null when neither
/// is the reason.
/// </summary>
public sealed record Classification(ActionRoute Route, string? Category, string Reason);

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

    /// <summary>A category (or `unclear`) and what matched it.</summary>
    readonly record struct Finding(string Category, string What);

    Classification Run(PermitRequest request)
    {
        var profileAllows = false;
        // An unclear action comes before every category; then the first category that is escalated for this agent.
        var findings = Findings(request, ref profileAllows).Where(f => f.Category == Unclear || _agent.Delegation.Escalate.Contains(f.Category)).ToList();
        if (findings.Count > 0)
        {
            var first = findings.FindIndex(f => f.Category == Unclear) is >= 0 and var i ? findings[i] : findings[0];
            return new(ActionRoute.Human, first.Category, Line(first.Category == Unclear ? $"it cannot be read with certainty: {first.What}" : first.What));
        }
        if (profileAllows)
        {
            return new(ActionRoute.Allow, null, "an edit in the agent's folder, allowed by the profile edits");
        }
        if (_agent.Role == "lead")
        {
            return new(ActionRoute.Human, null, "the request comes from a lead");
        }
        return _agent.Delegation.Lead
            ? new(ActionRoute.Lead, null, "in no category that is always for the human")
            : new(ActionRoute.Human, null, "leads do not answer for this agent");
    }

    static string Line(string text)
    {
        var flat = AdapterText.Flatten(text);
        return flat.Length <= MaxReason ? flat : string.Concat(flat.AsSpan(0, MaxReason - 1), "…");
    }

    List<Finding> Findings(PermitRequest request, ref bool profileAllows)
    {
        var tool = request.Tool;
        if (UnreadTools.Contains(tool))
        {
            return _allowed.Tool(tool, null) ? [] : [new(Unclear, $"the tool {tool}")];
        }
        if (ShellTools.Contains(tool))
        {
            if (_allowed.AnyCommand)
            {
                return [];
            }
            return Field(request, "command") is { } command ? new ShellClassifier(this, request.Cwd).Run(command) : [new(Unclear, "no command")];
        }
        if (WebTools.Contains(tool))
        {
            return _allowed.Tool(tool, Field(request, "url")) ? [] : [new(Network, $"the tool {tool}")];
        }
        if (tool == "apply_patch")
        {
            var files = request.Fields.SelectMany(f => PatchFile().Matches(f.Value)).Select(m => m.Groups["path"].Value).ToList();
            return files.Count == 0 ? [new(Unclear, "a patch without file names")] : Files(tool, true, files, request.Cwd, false, ref profileAllows);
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
            var found = Files(tool, writes, files, request.Cwd, !writes, ref profileAllows);
            if (SearchTools.Contains(tool))
            {
                // As `grep -r`: a folder, or no path at all, reaches every file below it.
                var where = PathFields.Select(f => Field(request, f)).OfType<string>().FirstOrDefault() ?? ".";
                Search(found, SensitivePaths.Resolve(where, request.Cwd), tool, hidden: true, links: false, file => _allowed.File(tool, false, file));
            }
            return found;
        }
        if (_allowed.Tool(tool, null))
        {
            return [];
        }
        if (Field(request, "command") is { } line)
        {
            // Another tool that runs a command line (Claude's Monitor).
            return new ShellClassifier(this, request.Cwd).Run(line);
        }
        if (request.Fields.Count == 0)
        {
            return [new(Unclear, $"the tool {tool} without inputs")];
        }
        // An unknown tool: any short value may be a path, and the tool may write.
        var other = new List<Finding>();
        foreach (var value in request.Fields.Select(f => f.Value).Where(v => v.Length is > 0 and <= 1000 && !v.Contains('\0')))
        {
            AddPath(other, SensitivePaths.Resolve(value, request.Cwd), $"{tool} {value}", writes: true, mayDelete: false);
        }
        // An address, or data that holds one. Prose that only quotes it (a message, a task) is not fetched.
        if (request.Fields.Select(f => f.Value.Trim()).FirstOrDefault(v => HasUrl(v) && (v[0] is '{' or '[' || !v.Any(char.IsWhiteSpace))) is { } url)
        {
            other.Add(new(Network, $"{tool} {url}"));
        }
        return other;
    }

    static bool HasUrl(string text) => text.Contains("://", StringComparison.Ordinal);

    /// <summary>A search below <paramref name="folder"/>; <paramref name="covered"/>: files a rule of the human lets it read.</summary>
    void Search(List<Finding> found, string folder, string what, bool hidden, bool links, Func<string, bool> covered)
    {
        if (_paths.SecretsIn(folder, hidden, links) is not { } secrets)
        {
            found.Add(new(Unclear, "a search in too many files"));
        }
        else if (!secrets.TrueForAll(s => covered(s)))
        {
            found.Add(new(Secrets, $"{what} (it reaches a credential file)"));
        }
    }

    static string? Field(PermitRequest request, string name) =>
        request.Fields.FirstOrDefault(f => f.Key == name).Value is { } value && !string.IsNullOrWhiteSpace(value) ? value : null;

    List<Finding> Files(string tool, bool writes, List<string> files, string cwd, bool glob, ref bool profileAllows)
    {
        var found = new List<Finding>();
        var inside = true;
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
