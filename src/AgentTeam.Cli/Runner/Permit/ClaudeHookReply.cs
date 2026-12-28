using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentTeam.Cli.Runner.Permit;

/// <summary>
/// `team permit --claude-hook` (010, contracts/delegation.md §3): Claude's `PreToolUse` hook. Claude runs reads, and some
/// shell commands, without asking anybody. The hook is silent only for reads it knows, for what a rule of the human allows and
/// for edits the profile allows. For the rest it answers `ask`, and Claude then calls `team permit --mcp`, which routes it.
/// </summary>
public static class ClaudeHookReply
{
    /// <summary>Well above <see cref="Classifier.Limit"/>, when the hook answers `ask` itself: one that Claude stops says nothing.</summary>
    public const int ClaudeTimeoutSeconds = 60;

    const string Failed = "team permit could not check this action";

    /// <summary>`--settings` for Claude. If the command itself cannot run, the shell prints the `ask`.</summary>
    public static string Settings(string teamExecutable) => new JsonObject
    {
        ["hooks"] = new JsonObject
        {
            ["PreToolUse"] = new JsonArray(new JsonObject
            {
                ["matcher"] = "*",
                ["hooks"] = new JsonArray(new JsonObject
                {
                    ["type"] = "command",
                    ["command"] = $"{CopilotHookFile.BashQuote(teamExecutable)} permit --claude-hook || printf '%s' '{Ask(Failed)}'",
                    ["timeout"] = ClaudeTimeoutSeconds,
                }),
            }),
        },
    }.ToJsonString(Plain);

    /// <summary>The JSON to print, or null to say nothing. Never throws. <paramref name="agent"/>: the runner's, null when unknown.</summary>
    public static async Task<string?> RunAsync(string input, Func<AgentSpec?> agent, TimeSpan limit)
    {
        try
        {
            return await Task.Run(() => Check(input, agent)).WaitAsync(limit);
        }
        catch (Exception)
        {
            return Ask(Failed);
        }
    }

    static string? Check(string input, Func<AgentSpec?> agent)
    {
        using var document = JsonDocument.Parse(input);
        var root = document.RootElement;
        if (agent() is not { } spec || root.Str("tool_name") is not { Length: > 0 } tool)
        {
            return Ask(Failed);
        }
        if (!spec.Delegation.IsOn || spec.Permissions is not (PermissionProfile.Ask or PermissionProfile.Edits))
        {
            return null;
        }
        var request = PermitRequest.FromInput(tool, root.Prop("tool_input") ?? default, root.Str("cwd") ?? spec.Workdir);
        var c = Classifier.Classify(spec, request);
        // A tool without inputs (a list of tasks) is left to Claude's own rules: only what it does could be unclear, not what it reads.
        return c.Route == ActionRoute.Allow || c.IsKnownRead || (c.Category == Classifier.Unclear && request.Fields.Count == 0 && !Classifier.NeedsInputs(tool))
            ? null
            : Ask(c.Category is null ? "a permission question" : $"{c.Category}: {c.Reason}");
    }

    static readonly JsonSerializerOptions Plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    static string Ask(string reason) => new JsonObject
    {
        ["hookSpecificOutput"] = new JsonObject
        {
            ["hookEventName"] = "PreToolUse",
            ["permissionDecision"] = "ask",
            ["permissionDecisionReason"] = reason,
        },
    }.ToJsonString(Plain);
}
