using System.Globalization;
using System.Text.Json;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Runner;

/// <summary>
/// OpenAI Codex CLI (specs/008-codex-adapter research.md R1-R7): `codex exec --json` for a first turn, `codex exec resume
/// &lt;id&gt;` afterwards. Codex chooses the session id (`thread_id` of the first event), the profile becomes the sandbox
/// (`sandbox_mode`), approvals are off in exec (what the sandbox does not allow is refused, never asked).
/// </summary>
public sealed class CodexAdapter : ICliAdapter
{
    /// <summary>Values of `model_reasoning_effort` an agent may ask for (`reasoningEffort` in agents.json).</summary>
    public static readonly IReadOnlyList<string> ReasoningEfforts = ["minimal", "low", "medium", "high", "xhigh"];

    public ProviderDescriptor Descriptor { get; } = new("codex", CliKind.Codex,
        SessionIdSource.Cli, CanAskPermission: false, SupportsReasoningEffort: true);
    public string Cli => Descriptor.Id;
    public string ExecutableName => Descriptor.Id;
    public Version MinimumVersion { get; } = new(0, 178, 0);

    public bool SessionIdFromCli => Descriptor.Session == SessionIdSource.Cli;

    public IReadOnlyList<(string Field, string Message)> Validate(AgentSpec agent)
    {
        var errors = AdapterText.CommonErrors(agent, Descriptor.SupportsReasoningEffort);
        if (agent.ReasoningEffort is { } effort && !ReasoningEfforts.Contains(effort))
            errors.Add(("reasoningEffort", $"'{AdapterText.OneLine(effort)}' is not one of {string.Join(", ", ReasoningEfforts)}"));
        // Codex has no config key for network access in read-only mode (architect, tested on 0.178): the team CLI could not
        // reach the server, so these profiles are refused rather than silently widened to workspace-write.
        if (agent.Permissions is PermissionProfile.Ask or PermissionProfile.ReadOnly)
            errors.Add(("permissions", "codex agents need permissions edits or trusted: in Codex read-only mode the team CLI cannot reach the server"));
        // Codex exec never asks, so there is nothing for `allow` to approve beyond the sandbox: accepted, ignored.
        // `deny` would need an execpolicy rules file, which exec cannot take for one run (research R4): refused, not ignored.
        for (var i = 0; i < agent.Deny.Count; i++)
        {
            errors.Add(($"deny[{i.ToString(CultureInfo.InvariantCulture)}]",
                "Codex cannot enforce deny rules (it has no per-run rules option): remove it, or use the readonly or ask profile"));
        }
        return errors;
    }

    public Version? ParseVersion(string versionOutput) => AdapterText.ParseVersion(versionOutput);

    static void EnsureBuildable(AgentSpec agent)
    {
        AdapterText.EnsureBuildable(agent);
        if (agent.Deny.Count > 0)
            throw new InvalidOperationException($"Agent '{agent.Name}': Codex cannot enforce deny rules.");
    }

    public CliInvocation BuildTurn(TurnRequest request)
    {
        EnsureBuildable(request.Agent);
        if (!request.CreateSession)
            RequireThreadId(request.SessionId);
        List<string> args = ["exec"];
        if (!request.CreateSession)
            args.Add("resume");
        args.AddRange(["--json", "--ignore-user-config", "--ignore-rules", "--skip-git-repo-check"]);
        if (request.CreateSession)
            args.AddRange(["-C", request.Agent.Workdir]); // `exec resume` has no -C: the process folder is the workdir
        AddCommon(args, request.Agent, "never");
        if (!request.CreateSession)
            args.Add(request.SessionId);
        args.Add(request.Prompt);
        return new CliInvocation(request.CliExecutable, args, request.Agent.Workdir, new Dictionary<string, string>());
    }

    public CliInvocation BuildAttach(TurnRequest request)
    {
        EnsureBuildable(request.Agent);
        RequireThreadId(request.SessionId);
        List<string> args = ["resume", request.SessionId];
        // A person is at the keyboard: what the sandbox does not allow is asked, not refused (trusted has no sandbox to ask for).
        AddCommon(args, request.Agent, request.Agent.Permissions == PermissionProfile.Trusted ? "never" : "on-request");
        return new CliInvocation(request.CliExecutable, args, request.Agent.Workdir, new Dictionary<string, string>());
    }

    /// <summary>Model, effort and the profile as sandbox flags (research R3): `-c` works on `exec`, `exec resume` and `resume`.</summary>
    static void AddCommon(List<string> args, AgentSpec agent, string approval)
    {
        if (!string.IsNullOrEmpty(agent.Model))
            args.AddRange(["-m", agent.Model]);
        if (!string.IsNullOrEmpty(agent.ReasoningEffort))
            args.AddRange(["-c", $"model_reasoning_effort={agent.ReasoningEffort}"]);
        var (mode, network) = agent.Permissions switch
        {
            PermissionProfile.Ask or PermissionProfile.ReadOnly => ("read-only", false),
            // The team CLI must reach the server: network on inside the workspace sandbox (a widening, documented).
            PermissionProfile.Edits => ("workspace-write", true),
            PermissionProfile.Trusted => ("danger-full-access", false),
            _ => throw new InvalidOperationException($"Unknown permission profile {agent.Permissions}."),
        };
        args.AddRange(["-c", $"sandbox_mode={mode}"]);
        if (network)
            args.AddRange(["-c", "sandbox_workspace_write.network_access=true"]);
        args.AddRange(["-c", $"approval_policy={approval}"]);
    }

    /// <summary>
    /// A thread id is data from the CLI that ends up as an argument of `exec resume` and `resume`: one token that cannot be
    /// read as an option (no leading '-', no spaces, line breaks or non-ASCII).
    /// </summary>
    public static bool IsThreadId(string? id) =>
        id is { Length: > 0 and <= 128 } && id[0] != '-' && Contracts.SecretRedaction.Clean(id) == id
        && id.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_' or '.');

    static void RequireThreadId(string id)
    {
        if (!IsThreadId(id))
            throw new InvalidOperationException("The Codex thread id is not usable as an argument.");
    }

    public string? SessionIdFrom(string stdoutLine) =>
        AdapterText.ParseObject(stdoutLine) is { } o && o.Str("type") == "thread.started" && o.Str("thread_id") is { } id && IsThreadId(id) ? id : null;

    public TurnReport Summarize(IReadOnlyList<string> stdout, IReadOnlyList<string> stderr, int exitCode)
    {
        string? session = null;
        var completed = false;
        JsonElement completion = default;
        string? failure = null;
        // What the CLI itself says (stderr, error and turn.failed events): never what a tool printed (finding 3).
        var diagnostics = new List<string>(stderr);
        foreach (var line in stdout)
        {
            if (AdapterText.ParseObject(line) is not { } o)
                continue;
            switch (o.Str("type"))
            {
                case "thread.started":
                    session = o.Str("thread_id") is { } id && IsThreadId(id) ? id : session;
                    break;
                case "turn.completed":
                    completed = true;
                    completion = o;
                    break;
                case "turn.failed" or "error":
                    failure = o.Prop("error")?.Str("message") ?? o.Str("message") ?? failure ?? "the turn failed";
                    diagnostics.Add(failure);
                    break;
            }
        }

        if (exitCode != 0 && diagnostics.Any(IsAuthMarker))
            return new TurnReport { Outcome = TurnOutcome.AuthFailed, SessionId = session, Error = "authentication failed: run `codex login`" };
        if (failure is not null)
            return new TurnReport { Outcome = TurnOutcome.Failed, SessionId = session, Error = AdapterText.OneLine(failure) };
        if (!completed)
            return new TurnReport { Outcome = TurnOutcome.Failed, SessionId = session, Error = AdapterText.NoResult(stderr, exitCode) };
        return new TurnReport
        {
            Tokens = UsageReader.Read(completion, true),
            ContextTokens = UsageReader.Count(completion, "context_tokens"),
            Outcome = exitCode == 0 ? TurnOutcome.Ok : TurnOutcome.Failed,
            SessionId = session,
            Error = exitCode == 0 ? null : $"exit {exitCode.ToString(CultureInfo.InvariantCulture)}",
        };
    }

    static bool IsAuthMarker(string line) =>
        line.Contains("Not logged in", StringComparison.OrdinalIgnoreCase)
        || line.Contains("401 Unauthorized", StringComparison.OrdinalIgnoreCase)
        || line.Contains("codex login", StringComparison.Ordinal) && line.Contains("Error", StringComparison.Ordinal);

    public string? Describe(string stdoutLine)
    {
        if (AdapterText.ParseObject(stdoutLine) is not { } o)
            return null;
        var item = o.Prop("item");
        return (o.Str("type"), item?.Str("type")) switch
        {
            ("item.completed", "agent_message") when item!.Value.Str("text") is { } t && !string.IsNullOrWhiteSpace(t) => $"say: {AdapterText.OneLine(t)}",
            ("item.started", "command_execution") => $"run: {AdapterText.OneLine(item!.Value.Str("command") ?? "?")}",
            ("item.completed", "command_execution") => DescribeCommandEnd(item!.Value),
            // The shell is a tool too ("exec"): its command shows as `run:`; other tools (MCP) are named.
            ("item.started", "tool_call") when item!.Value.Str("tool") is { Length: > 0 } tool && tool != "exec" => $"tool: {AdapterText.OneLine(tool)}",
            ("turn.completed", _) => DescribeUsage(o),
            _ => null,
        };
    }

    static string DescribeCommandEnd(JsonElement item)
    {
        var code = item.Prop("exit_code") is { ValueKind: JsonValueKind.Number } c ? c.GetInt32().ToString(CultureInfo.InvariantCulture) : "?";
        var first = (item.Str("aggregated_output") ?? "").Split('\n').FirstOrDefault(l => !string.IsNullOrWhiteSpace(l));
        return first is null ? $"exit {code}" : $"exit {code}: {AdapterText.OneLine(first)}";
    }

    static string DescribeUsage(JsonElement turn)
    {
        if (turn.Prop("usage") is not { } usage)
            return "result: ok";
        string Tokens(string name) => usage.Prop(name) is { ValueKind: JsonValueKind.Number } n ? n.GetInt64().ToString(CultureInfo.InvariantCulture) : "?";
        return $"result: ok, usage {Tokens("input_tokens")} in / {Tokens("cached_input_tokens")} cached / {Tokens("output_tokens")} out";
    }
}
