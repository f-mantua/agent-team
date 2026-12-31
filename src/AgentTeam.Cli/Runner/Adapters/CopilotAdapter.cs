using System.Globalization;
using System.Text.Json;
using AgentTeam.Cli.Runner.Permit;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Runner;

/// <summary>GitHub Copilot CLI (contracts/adapters.md): `copilot -p … --output-format json`, permissions through the permit hook.</summary>
public sealed class CopilotAdapter : ICliAdapter
{
    /// <summary>The rule every agent gets: it talks to the team through the `team` CLI.</summary>
    public const string BaseRule = "shell(team:*)";

    /// <summary>Tools offered to a `readonly` agent: reading and searching, and the shell for `team` and read-only commands.</summary>
    public static readonly IReadOnlyList<string> ReadOnlyTools = ["view", "grep", "glob", "bash"];

    public ProviderDescriptor Descriptor { get; } = new("copilot", CliKind.Copilot,
        SessionIdSource.Runner, CanAskPermission: true, RequiresCopilotHook: true);
    public string Cli => Descriptor.Id;
    public string ExecutableName => Descriptor.Id;
    public Version MinimumVersion { get; } = new(1, 0, 100);

    /// <summary>
    /// Fields are relative to the agent (`allow[1]`, `acceptRisk`): whoever reads `agents.json` prefixes `agents[i].`.
    /// `allow` must stay in the subset permit can match (contracts/permit.md); `deny` is passed verbatim.
    /// </summary>
    public IReadOnlyList<(string Field, string Message)> Validate(AgentSpec agent)
    {
        var errors = AdapterText.CommonErrors(agent, Descriptor.SupportsReasoningEffort);
        for (var j = 0; j < agent.Allow.Count; j++)
        {
            var rule = agent.Allow[j];
            if (AdapterText.RuleError(rule) is null && !CopilotRules.IsSupported(rule))
            {
                errors.Add(($"allow[{j.ToString(CultureInfo.InvariantCulture)}]",
                    $"'{rule}' is not a rule team permit can match for Copilot: use shell, shell(<cmd>), shell(<cmd>:*), " +
                    "write, write(<glob>), <mcp-server> or <mcp-server>(<tool>)"));
            }
        }
        return errors;
    }

    public Version? ParseVersion(string versionOutput) => AdapterText.ParseVersion(versionOutput);

    public CliInvocation BuildTurn(TurnRequest request)
    {
        AdapterText.EnsureBuildable(request.Agent);
        List<string> args = ["-p", request.Prompt, "--output-format", "json", "--no-ask-user",
            request.CreateSession ? $"--session-id={request.SessionId}" : $"--resume={request.SessionId}"];
        AddCommon(args, request.Agent);
        return Invocation(request, args);
    }

    public CliInvocation BuildAttach(TurnRequest request)
    {
        AdapterText.EnsureBuildable(request.Agent);
        List<string> args = [$"--resume={request.SessionId}"];
        AddCommon(args, request.Agent);
        return Invocation(request, args);
    }

    /// <summary>Profile flags (one `--flag=rule` per rule, so a rule is never read as the prompt) and model.</summary>
    static void AddCommon(List<string> args, AgentSpec agent)
    {
        switch (agent.Permissions)
        {
            case PermissionProfile.Ask or PermissionProfile.Edits:
                args.Add($"--allow-tool={BaseRule}");
                if (agent.Permissions == PermissionProfile.Edits)
                    args.Add("--allow-tool=write");
                args.AddRange(agent.Allow.Select(r => $"--allow-tool={r}"));
                break;
            case PermissionProfile.ReadOnly:
                args.Add("--available-tools");
                args.AddRange(ReadOnlyTools);
                args.Add($"--allow-tool={BaseRule}");
                break;
            case PermissionProfile.Trusted:
                args.Add("--allow-all");
                break;
            default:
                throw new InvalidOperationException($"Unknown permission profile {agent.Permissions}.");
        }
        args.AddRange(agent.Deny.Select(r => $"--deny-tool={r}"));
        if (!string.IsNullOrEmpty(agent.Model))
            args.AddRange(["--model", agent.Model]);
    }

    static CliInvocation Invocation(TurnRequest request, List<string> args) =>
        new(request.CliExecutable, args, request.Agent.Workdir, new Dictionary<string, string>());

    public TurnReport Summarize(IReadOnlyList<string> stdout, IReadOnlyList<string> stderr, int exitCode)
    {
        string? session = null;
        JsonElement? result = null;
        foreach (var line in stdout)
        {
            if (AdapterText.ParseObject(line) is not { } o)
                continue;
            switch (o.Str("type"))
            {
                case "session.start" or "session.resume":
                    session = o.Prop("data")?.Str("sessionId") ?? session;
                    break;
                case "result":
                    result = o;
                    session = o.Str("sessionId") ?? session;
                    break;
            }
        }

        if (exitCode != 0 && AdapterText.IsAuthFailure(stdout.Concat(stderr)))
            return new TurnReport { Outcome = TurnOutcome.AuthFailed, SessionId = session, Error = "authentication failed: log in to Copilot CLI again" };
        if (result is not { } r)
            return new TurnReport { Outcome = TurnOutcome.Failed, SessionId = session, Error = AdapterText.NoResult(stderr, exitCode) };

        var reported = r.Prop("exitCode") is { ValueKind: JsonValueKind.Number } e ? e.GetInt32() : exitCode;
        var code = reported != 0 ? reported : exitCode;
        return new TurnReport
        {
            Outcome = code == 0 ? TurnOutcome.Ok : TurnOutcome.Failed,
            SessionId = session,
            Error = code == 0 ? null : $"exit {code.ToString(CultureInfo.InvariantCulture)}",
        };
    }

    public string? Describe(string stdoutLine)
    {
        if (AdapterText.ParseObject(stdoutLine) is not { } o || o.Prop("ephemeral") is { ValueKind: JsonValueKind.True })
            return null;
        var data = o.Prop("data");
        switch (o.Str("type"))
        {
            case "assistant.message":
                return data?.Str("content") is { } text && !string.IsNullOrWhiteSpace(text) ? $"say: {AdapterText.OneLine(text)}" : null;
            case "tool.execution_start":
                return $"tool {AdapterText.OneLine(data?.Str("toolName") ?? "?")}: {AdapterText.ToolArgument(data?.Prop("arguments"))}";
            case "tool.execution_complete":
                if (data?.Prop("success") is { ValueKind: JsonValueKind.True })
                    return "tool ok";
                return data?.Prop("error")?.Str("message") is { Length: > 0 } msg ? $"tool error: {AdapterText.OneLine(msg)}" : "tool error";
            case "result":
                var parts = new List<string>();
                if (o.Prop("exitCode") is { ValueKind: JsonValueKind.Number } exit)
                    parts.Add($"exit {exit.GetInt32().ToString(CultureInfo.InvariantCulture)}");
                if (o.Prop("usage")?.Prop("premiumRequests") is { ValueKind: JsonValueKind.Number } pr)
                    parts.Add(AdapterText.Plural(pr.GetInt64(), "premium request"));
                return parts.Count == 0 ? "result" : "result: " + string.Join(", ", parts);
            default:
                return null;
        }
    }
}
