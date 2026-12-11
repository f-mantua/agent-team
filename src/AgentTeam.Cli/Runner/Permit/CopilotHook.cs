using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentTeam.Cli.Runner.Permit;

/// <summary>
/// `team permit --copilot-hook` (contracts/permit.md): one `permissionRequest` on stdin, one verdict on stdout, or
/// nothing to let Copilot apply its own `--allow-tool` rules. Never fails: an error is a deny with the reason.
/// </summary>
public static class CopilotHook
{
    /// <summary>The JSON to print, or null to print nothing.</summary>
    public static async Task<string?> RunAsync(string input, Func<CancellationToken, Task<PermitSession>> open, CancellationToken ct)
    {
        try
        {
            if (!TryRead(input, out var tool, out var toolInput, out var cwd))
                return Deny("team permit: unreadable permission request");
            using var session = await open(ct);
            var agent = session.Agent;
            // readonly and trusted have no permit: Copilot's own rules decide (contracts/adapters.md).
            if (agent.Permissions is not (PermissionProfile.Ask or PermissionProfile.Edits))
                return null;
            if (CopilotRules.MatchesAny(RulesOf(agent), tool, toolInput))
                return null;
            var verdict = await session.DecideAsync(new PermitRequest(tool, PermitSession.ArgumentsOf(toolInput), cwd ?? agent.Workdir), ct);
            return verdict.Allowed ? new JsonObject { ["behavior"] = "allow" }.ToJsonString() : Deny(verdict.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Never rely on Copilot's handling of a failed hook.
            return Deny($"team permit failed: {ex.Message}");
        }
    }

    /// <summary>The rules Copilot itself was given for this agent (CopilotAdapter): base, `write` for edits, `allow`.</summary>
    static IEnumerable<string> RulesOf(AgentSpec agent)
    {
        yield return CopilotAdapter.BaseRule;
        if (agent.Permissions == PermissionProfile.Edits)
            yield return "write";
        foreach (var rule in agent.Allow)
            yield return rule;
    }

    static bool TryRead(string input, out string tool, out JsonElement toolInput, out string? cwd)
    {
        tool = "";
        toolInput = default;
        cwd = null;
        try
        {
            using var doc = JsonDocument.Parse(input);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("toolName", out var name) || name.ValueKind != JsonValueKind.String
                || name.GetString() is not { Length: > 0 } toolName)
                return false;
            tool = toolName;
            toolInput = root.TryGetProperty("toolInput", out var ti) ? ti.Clone() : JsonDocument.Parse("{}").RootElement.Clone();
            cwd = root.TryGetProperty("cwd", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    static string Deny(string? message) => PermitSession.Deny(message).ToJsonString();
}
