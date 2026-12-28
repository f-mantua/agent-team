using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentTeam.Cli.Runner.Permit;

/// <summary>
/// `team permit --copilot-hook` (contracts/permit.md): one `permissionRequest` on stdin, one verdict on stdout, or
/// nothing to let Copilot apply its own `--allow-tool` rules. Never fails: an error is a deny with the reason.
/// </summary>
public static class CopilotHook
{
    /// <summary>The JSON to print, or null to print nothing (the work after the reply runs before this returns).</summary>
    public static async Task<string?> RunAsync(string input, Func<CancellationToken, Task<PermitSession>> open, CancellationToken ct)
    {
        string? output = null;
        await RunAsync(input, open, line =>
        {
            output = line;
            return Task.CompletedTask;
        }, ct);
        return output;
    }

    /// <summary>
    /// Writes the verdict with <paramref name="write"/> (nothing to let Copilot's rules decide), then runs the verdict's
    /// after-reply work (the expired notice: Copilot is not kept waiting for it), then closes the session.
    /// </summary>
    public static async Task RunAsync(string input, Func<CancellationToken, Task<PermitSession>> open, Func<string, Task> write,
        CancellationToken ct)
    {
        PermitSession? session = null;
        try
        {
            string? output;
            Func<Task>? after = null;
            try
            {
                output = await DecideAsync(input, open, s => session = s, v => after = v.AfterReply, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Never rely on Copilot's handling of a failed hook.
                output = Deny($"team permit failed: {ex.Message}");
            }
            if (output is not null)
            {
                await write(output);
            }
            if (after is not null)
            {
                await after();
            }
        }
        finally
        {
            session?.Dispose();
        }
    }

    static async Task<string?> DecideAsync(string input, Func<CancellationToken, Task<PermitSession>> open, Action<PermitSession> opened,
        Action<PermitVerdict> decided, CancellationToken ct)
    {
        if (!TryRead(input, out var tool, out var toolInput, out var cwd))
            return Deny("team permit: unreadable permission request");
        var session = await open(ct);
        opened(session);
        var agent = session.Agent;
        // readonly and trusted have no permit: Copilot's own rules decide (contracts/adapters.md).
        if (agent.Permissions is not (PermissionProfile.Ask or PermissionProfile.Edits))
            return null;
        var request = PermitRequest.FromInput(tool, toolInput, cwd ?? agent.Workdir);
        // 010: a rule matches the start of a line; what follows, or a protected file, may still be for the human.
        if (CopilotRules.MatchesAny(RulesOf(agent), tool, toolInput)
            && (!agent.Delegation.IsOn || (await Classifier.ClassifyAsync(agent, request, ct)).Category is null))
            return null;
        var verdict = await session.DecideAsync(request, ct);
        decided(verdict);
        return verdict.Allowed ? new JsonObject { ["behavior"] = "allow" }.ToJsonString() : Deny(verdict.Message);
    }

    /// <summary>The rules Copilot itself was given for this agent (CopilotAdapter): base, `write` for edits, `allow`.</summary>
    static IEnumerable<string> RulesOf(AgentSpec agent)
    {
        yield return CopilotAdapter.BaseRule;
        // 010: with delegation on it gives way to the classification, which allows edits in the worktree.
        if (agent.Permissions == PermissionProfile.Edits && !agent.Delegation.IsOn)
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
