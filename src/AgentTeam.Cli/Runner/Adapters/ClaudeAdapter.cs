using System.Globalization;
using System.Text;
using System.Text.Json;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Runner;

/// <summary>Claude Code (contracts/adapters.md): `claude -p … --output-format stream-json`, permissions through `team permit --mcp`.</summary>
public sealed class ClaudeAdapter : ICliAdapter
{
    /// <summary>Rules every agent gets: it talks to the team through the `team` CLI and may read the code.</summary>
    /// <summary>The `team` subcommands an agent uses for the protocol; any other `team` command is a permission question.</summary>
    public static readonly IReadOnlyList<string> ProtocolCommands =
    [
        "status", "members", "busy", "idle", "send", "inbox", "ack", "thread", "ask", "answer", "board", "task",
        "contract show", "contract list", "contract subscribe", "reserve", "release", "reservations",
        "pr list", // 011: not check, it uses the human's GitHub sign-in
        "permission list", "permission approve", "permission deny", "permission escalate", // 010: not block, the human's
    ];

    /// <summary>
    /// Always allowed (HOTFIX-005): the agent's own protocol commands, `team --as &lt;name&gt; &lt;subcommand&gt;` one by one (not any
    /// `team`, which allowed `team --as human …`), and reading inside the working folder: `Read(./**)`, which Claude
    /// also applies to Glob and Grep (`Glob(path)`/`Grep(path)` rules are not matched); outside it asks.
    /// </summary>
    public static IReadOnlyList<string> BaseRules(string agent) =>
        [.. ProtocolCommands.Select(c => $"Bash(team --as {agent} {c}:*)"), "Read(./**)"];

    /// <summary>The permit MCP tool Claude calls for anything its allowed tools do not cover.</summary>
    public const string PermitTool = "mcp__team-permit__approve";

    public ProviderDescriptor Descriptor { get; } = new("claude", CliKind.Claude,
        SessionIdSource.Runner, CanAskPermission: true);
    public string Cli => Descriptor.Id;
    public string ExecutableName => Descriptor.Id;
    public Version MinimumVersion { get; } = new(2, 1, 0);

    public IReadOnlyList<(string Field, string Message)> Validate(AgentSpec agent) => AdapterText.CommonErrors(agent, Descriptor.SupportsReasoningEffort);

    public Version? ParseVersion(string versionOutput) => AdapterText.ParseVersion(versionOutput);

    public CliInvocation BuildTurn(TurnRequest request)
    {
        AdapterText.EnsureBuildable(request.Agent);
        List<string> args = ["-p", request.Prompt, "--output-format", "stream-json", "--verbose"];
        if (request.CreateSession)
            args.AddRange(["--session-id", request.SessionId]);
        else
            args.AddRange(["--resume", request.SessionId]);
        AddCommon(args, request);
        return Invocation(request, args);
    }

    public CliInvocation BuildAttach(TurnRequest request)
    {
        AdapterText.EnsureBuildable(request.Agent);
        List<string> args = ["--resume", request.SessionId];
        AddCommon(args, request);
        return Invocation(request, args);
    }

    /// <summary>Profile flags, model, and the permit MCP server as the only MCP server.</summary>
    static void AddCommon(List<string> args, TurnRequest request)
    {
        var agent = request.Agent;
        switch (agent.Permissions)
        {
            case PermissionProfile.Ask or PermissionProfile.Edits:
                args.AddRange(["--permission-mode", agent.Permissions == PermissionProfile.Edits && !agent.Delegation.IsOn ? "acceptEdits" : "default"]);
                args.Add("--allowedTools");
                args.AddRange(BaseRules(agent.Name));
                args.AddRange(agent.Allow);
                AddDeny(args, agent);
                args.AddRange(["--permission-prompt-tool", PermitTool]);
                // 010: every edit reaches permit (default mode), and the hook makes Claude ask for reads and commands that
                // it would run by itself although they are always for the human.
                if (agent.Delegation.IsOn)
                    args.AddRange(["--settings", Permit.ClaudeHookReply.Settings(request.TeamExecutable)]);
                break;
            case PermissionProfile.ReadOnly:
                args.AddRange(["--permission-mode", "dontAsk", "--allowedTools"]);
                args.AddRange(BaseRules(agent.Name));
                AddDeny(args, agent);
                break;
            case PermissionProfile.Trusted:
                args.AddRange(["--permission-mode", "bypassPermissions"]);
                AddDeny(args, agent);
                break;
            default:
                throw new InvalidOperationException($"Unknown permission profile {agent.Permissions}.");
        }
        if (!string.IsNullOrEmpty(agent.Model))
            args.AddRange(["--model", agent.Model]);
        args.AddRange(["--mcp-config", McpConfig(request.TeamExecutable, agent.Name), "--strict-mcp-config"]);
    }

    static void AddDeny(List<string> args, AgentSpec agent)
    {
        if (agent.Deny.Count == 0)
            return;
        args.Add("--disallowedTools");
        args.AddRange(agent.Deny);
    }

    /// <summary>Inline `--mcp-config`: only `team permit --mcp --as &lt;name&gt;`.</summary>
    static string McpConfig(string teamExecutable, string agentName)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteStartObject("mcpServers");
            w.WriteStartObject("team-permit");
            w.WriteString("command", teamExecutable);
            w.WriteStartArray("args");
            foreach (var a in (string[])["permit", "--mcp", "--as", agentName])
                w.WriteStringValue(a);
            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    static CliInvocation Invocation(TurnRequest request, List<string> args)
    {
        // Claude waits for an MCP tool at most MCP_TOOL_TIMEOUT ms, and by default gives up after 30 minutes without a word
        // from it (the second limit): permit, which says nothing until the answer, must be able to wait for the human.
        var timeoutMs = ((request.Agent.LongestPermissionMinutes + 1L) * 60_000).ToString(CultureInfo.InvariantCulture);
        var env = new Dictionary<string, string> { ["MCP_TOOL_TIMEOUT"] = timeoutMs, ["CLAUDE_CODE_MCP_TOOL_IDLE_TIMEOUT"] = timeoutMs };
        // 010: permit reads relative paths from the working folder, so Claude's shell must start every command there.
        if (request.Agent.Delegation.IsOn)
            env["CLAUDE_BASH_MAINTAIN_PROJECT_WORKING_DIR"] = "1";
        return new CliInvocation(request.CliExecutable, args, request.Agent.Workdir, env);
    }

    public TurnReport Summarize(IReadOnlyList<string> stdout, IReadOnlyList<string> stderr, int exitCode)
    {
        string? session = null;
        long? context = null;
        JsonElement? result = null;
        foreach (var line in stdout)
        {
            if (AdapterText.ParseObject(line) is not { } o)
                continue;
            switch (o.Str("type"))
            {
                case "system" when o.Str("subtype") == "init":
                    session = o.Str("session_id") ?? session;
                    break;
                case "assistant" when o.Str("parent_tool_use_id") is null &&
                    o.Prop("message") is { ValueKind: JsonValueKind.Object } message:
                    if (UsageReader.Read(message, false) is { Input: long input } usage)
                    {
                        var measured = input + (usage.CacheRead ?? 0) + (usage.CacheWrite ?? 0);
                        if (measured != 0 || message.Str("model") != "<synthetic>") context = measured;
                    }
                    break;
                case "result":
                    result = o;
                    session = o.Str("session_id") ?? session;
                    break;
            }
        }

        if (exitCode != 0 && AdapterText.IsAuthFailure(stdout.Concat(stderr)))
            return new TurnReport { Outcome = TurnOutcome.AuthFailed, SessionId = session, Error = "authentication failed: log in to Claude Code again" };
        if (result is not { } r)
            return new TurnReport { Outcome = TurnOutcome.Failed, SessionId = session, Error = AdapterText.NoResult(stderr, exitCode) };

        decimal? cost = r.Prop("total_cost_usd") is { ValueKind: JsonValueKind.Number } c ? c.GetDecimal() : null;
        var subtype = AdapterText.OneLine(r.Str("subtype") ?? "unknown");
        var isError = r.Prop("is_error") is { ValueKind: JsonValueKind.True };
        string? error = null;
        if (isError || subtype != "success")
            error = r.Str("result") is { Length: > 0 } text ? $"{subtype}: {AdapterText.OneLine(text)}" : subtype;
        else if (exitCode != 0)
            error = $"exit {exitCode.ToString(CultureInfo.InvariantCulture)}";

        return new TurnReport
        {
            Outcome = error is null ? TurnOutcome.Ok : TurnOutcome.Failed,
            SessionId = session,
            LimitReset = isError && r.Str("result") is string textResult &&
                textResult.StartsWith(LimitPrefix, StringComparison.Ordinal) ? textResult[LimitPrefix.Length..].Trim() : null,
            CostUsd = cost,
            Tokens = UsageReader.Read(r, false),
            ContextTokens = context ?? UsageReader.Count(r, "context_tokens"),
            Error = error,
        };
    }

    private const string LimitPrefix = "You've hit your 5-hour limit · resets";

    public static DateTimeOffset? ResetAt(string text, DateTimeOffset now)
    {
        var zone = TimeZoneInfo.Local;
        var open = text.LastIndexOf('(');
        if (open >= 0 && text.EndsWith(')'))
        {
            if (!TimeZoneInfo.TryFindSystemTimeZoneById(text[(open + 1)..^1], out zone)) return null;
            text = text[..open].Trim();
        }
        if (!TimeOnly.TryParseExact(text, ["htt", "h:mmtt", "H:mm", "HH:mm"], CultureInfo.InvariantCulture,
            DateTimeStyles.AllowWhiteSpaces, out var clock)) return null;
        var local = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        var reset = local.Date + clock.ToTimeSpan();
        if (reset <= local) reset = reset.AddDays(1);
        if (zone.IsInvalidTime(reset) || zone.IsAmbiguousTime(reset)) return null;
        var utc = TimeZoneInfo.ConvertTimeToUtc(reset, zone);
        return utc > now && utc <= now.AddMinutes(305) ? utc : null;
    }

    public string? Describe(string stdoutLine)
    {
        if (AdapterText.ParseObject(stdoutLine) is not { } o)
            return null;
        return o.Str("type") switch
        {
            "assistant" => Join(Content(o).Select(DescribeAssistant)),
            "user" => Join(Content(o).Select(DescribeToolResult)),
            "result" => DescribeResult(o),
            _ => null,
        };
    }

    static IEnumerable<JsonElement> Content(JsonElement line) =>
        line.Prop("message")?.Prop("content") is { ValueKind: JsonValueKind.Array } items ? items.EnumerateArray() : [];

    static string? Join(IEnumerable<string?> parts)
    {
        var shown = parts.OfType<string>().ToList();
        return shown.Count == 0 ? null : string.Join(" · ", shown);
    }

    static string? DescribeAssistant(JsonElement item) => item.Str("type") switch
    {
        "text" when item.Str("text") is { } t && !string.IsNullOrWhiteSpace(t) => $"say: {AdapterText.OneLine(t)}",
        "tool_use" => $"tool {AdapterText.OneLine(item.Str("name") ?? "?")}: {AdapterText.ToolArgument(item.Prop("input"))}",
        _ => null,
    };

    static string? DescribeToolResult(JsonElement item)
    {
        if (item.Str("type") != "tool_result")
            return null;
        if (item.Prop("is_error") is not { ValueKind: JsonValueKind.True })
            return "tool ok";
        var text = item.Prop("content") switch
        {
            { ValueKind: JsonValueKind.String } s => s.GetString(),
            { ValueKind: JsonValueKind.Array } a => string.Join(' ', a.EnumerateArray().Select(p => p.Str("text")).OfType<string>()),
            _ => null,
        };
        return string.IsNullOrWhiteSpace(text) ? "tool error" : $"tool error: {AdapterText.OneLine(text)}";
    }

    static string DescribeResult(JsonElement o)
    {
        var parts = new List<string> { AdapterText.OneLine(o.Str("subtype") ?? "unknown") };
        if (o.Prop("total_cost_usd") is { ValueKind: JsonValueKind.Number } c)
            // An estimate at API prices, not a charge: a subscription login pays nothing extra (T082).
            parts.Add("est. API cost $" + c.GetDecimal().ToString("0.00", CultureInfo.InvariantCulture));
        if (o.Prop("num_turns") is { ValueKind: JsonValueKind.Number } n)
            parts.Add(AdapterText.Plural(n.GetInt64(), "turn"));
        if (o.Prop("permission_denials") is { ValueKind: JsonValueKind.Array } d && d.GetArrayLength() > 0)
            parts.Add($"{d.GetArrayLength().ToString(CultureInfo.InvariantCulture)} denied");
        return "result: " + string.Join(", ", parts);
    }
}
