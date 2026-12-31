using AgentTeam.Cli.Runner;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>Claude Code adapter (specs/005 contracts/adapters.md): arguments per profile and recorded output.</summary>
public class ClaudeAdapterTests
{
    const string Session = "e5161762-c951-44d1-a6a0-c9a71229f0f2";
    const string McpConfig = """{"mcpServers":{"team-permit":{"command":"/opt/team/team","args":["permit","--mcp","--as","be-dev"]}}}""";

    readonly ClaudeAdapter _adapter = new();

    internal static AgentSpec Agent(
        PermissionProfile profile = PermissionProfile.Ask, string cli = "claude", string? model = null,
        string[]? allow = null, string[]? deny = null, bool acceptRisk = false, int permissionTimeoutMinutes = 15) => new()
        {
            Name = "be-dev",
            Role = "dev",
            Cli = cli,
            Model = model,
            Workdir = "/work/shop",
            Permissions = profile,
            Allow = allow ?? [],
            Deny = deny ?? [],
            AcceptRisk = acceptRisk,
            PermissionTimeoutMinutes = permissionTimeoutMinutes,
        };

    internal static TurnRequest Request(AgentSpec agent, bool create = true, string exe = "/usr/bin/claude") => new()
    {
        Agent = agent,
        SessionId = Session,
        CreateSession = create,
        Prompt = "You have new messages.",
        TeamExecutable = "/opt/team/team",
        CliExecutable = exe,
    };

    internal static string[] Recorded(string name) =>
        File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Runner", "Recorded", name));

    /// <summary>
    /// HOTFIX-005: the agent's own protocol subcommands one by one (anything else of `team` asks), and reading inside
    /// the working folder only (Claude applies Read rules to Glob and Grep; outside it asks).
    /// </summary>
    static readonly string[] Base =
    [
        "Bash(team --as be-dev status:*)", "Bash(team --as be-dev members:*)", "Bash(team --as be-dev busy:*)",
        "Bash(team --as be-dev idle:*)", "Bash(team --as be-dev send:*)", "Bash(team --as be-dev inbox:*)",
        "Bash(team --as be-dev ack:*)", "Bash(team --as be-dev thread:*)", "Bash(team --as be-dev ask:*)",
        "Bash(team --as be-dev answer:*)", "Bash(team --as be-dev board:*)", "Bash(team --as be-dev task:*)",
        "Bash(team --as be-dev contract show:*)", "Bash(team --as be-dev contract list:*)",
        "Bash(team --as be-dev contract subscribe:*)", "Bash(team --as be-dev reserve:*)",
        "Bash(team --as be-dev release:*)", "Bash(team --as be-dev reservations:*)",
        "Bash(team --as be-dev pr list:*)",
        "Bash(team --as be-dev permission list:*)", "Bash(team --as be-dev permission approve:*)",
        "Bash(team --as be-dev permission deny:*)", "Bash(team --as be-dev permission escalate:*)",
        "Read(./**)",
    ];

    [Fact]
    public void Base_rules_never_allow_reading_outside_the_working_folder_nor_any_team_command()
    {
        Assert.Equal(Base, ClaudeAdapter.BaseRules("be-dev"));
        Assert.DoesNotContain("Read", Base);
        Assert.DoesNotContain("Glob", Base);
        Assert.DoesNotContain("Grep", Base);
        Assert.DoesNotContain(Base, r => r.StartsWith("Bash(team:", StringComparison.Ordinal) || r == "Bash(team --as be-dev:*)");
    }

    static string[] Turn(params string[] tail) =>
        ["-p", "You have new messages.", "--output-format", "stream-json", "--verbose", "--session-id", Session, .. tail,
         "--mcp-config", McpConfig, "--strict-mcp-config"];

    [Fact]
    public void Identity_and_minimum_version()
    {
        Assert.Equal("claude", _adapter.Cli);
        Assert.Equal("claude", _adapter.ExecutableName);
        Assert.Equal(new Version(2, 1, 0), _adapter.MinimumVersion);
    }

    [Fact]
    public void Ask_turn_allows_the_base_rules_and_the_agent_rules_and_asks_permit_for_the_rest()
    {
        var inv = _adapter.BuildTurn(Request(Agent(allow: ["Bash(dotnet test:*)", "Edit"])));

        Assert.Equal("/usr/bin/claude", inv.FileName);
        Assert.Equal("/work/shop", inv.WorkingDirectory);
        Assert.Equal(Turn([
            "--permission-mode", "default",
            "--allowedTools", .. Base, "Bash(dotnet test:*)", "Edit",
            "--permission-prompt-tool", "mcp__team-permit__approve"]), inv.Arguments);
    }

    [Fact]
    public void Deny_rules_are_passed_verbatim()
    {
        var inv = _adapter.BuildTurn(Request(Agent(deny: ["Bash(git push:*)", "WebFetch"])));

        Assert.Equal(Turn([
            "--permission-mode", "default",
            "--allowedTools", .. Base,
            "--disallowedTools", "Bash(git push:*)", "WebFetch",
            "--permission-prompt-tool", "mcp__team-permit__approve"]), inv.Arguments);
    }

    [Fact]
    public void Edits_turn_is_ask_with_accept_edits()
    {
        var inv = _adapter.BuildTurn(Request(Agent(PermissionProfile.Edits)));

        Assert.Equal(Turn([
            "--permission-mode", "acceptEdits",
            "--allowedTools", .. Base,
            "--permission-prompt-tool", "mcp__team-permit__approve"]), inv.Arguments);
    }

    [Fact]
    public void Readonly_turn_allows_only_the_base_rules_and_never_asks()
    {
        var inv = _adapter.BuildTurn(Request(Agent(PermissionProfile.ReadOnly, allow: ["Edit"], deny: ["WebFetch"])));

        Assert.Equal(Turn([
            "--permission-mode", "dontAsk",
            "--allowedTools", .. Base,
            "--disallowedTools", "WebFetch"]), inv.Arguments);
        Assert.DoesNotContain("--permission-prompt-tool", inv.Arguments);
    }

    [Fact]
    public void Trusted_turn_bypasses_permissions_but_keeps_deny_rules()
    {
        var inv = _adapter.BuildTurn(Request(Agent(PermissionProfile.Trusted, deny: ["Bash(rm:*)"], acceptRisk: true)));

        Assert.Equal(Turn(
            "--permission-mode", "bypassPermissions",
            "--disallowedTools", "Bash(rm:*)"), inv.Arguments);
    }

    [Fact]
    public void Trusted_without_accept_risk_is_invalid_and_never_built()
    {
        var agent = Agent(PermissionProfile.Trusted);

        Assert.Contains(_adapter.Validate(agent), e => e.Field == "acceptRisk");
        Assert.Throws<InvalidOperationException>(() => _adapter.BuildTurn(Request(agent)));
        Assert.Throws<InvalidOperationException>(() => _adapter.BuildAttach(Request(agent)));
    }

    [Fact]
    public void Later_turns_resume_the_session()
    {
        var args = _adapter.BuildTurn(Request(Agent(), create: false)).Arguments;

        Assert.Equal(["--resume", Session], args.Skip(5).Take(2));
        Assert.DoesNotContain("--session-id", args);
    }

    [Fact]
    public void Model_is_passed_when_set()
    {
        var args = _adapter.BuildTurn(Request(Agent(model: "opus"))).Arguments.ToList();

        var i = args.IndexOf("--model");
        Assert.True(i > 0);
        Assert.Equal("opus", args[i + 1]);
        Assert.DoesNotContain("--model", _adapter.BuildTurn(Request(Agent())).Arguments);
    }

    [Fact]
    public void Mcp_config_escapes_the_team_path_and_the_agent_name()
    {
        var req = Request(Agent()) with { TeamExecutable = """C:\Tools\team "x"\team.exe""" };

        var args = _adapter.BuildTurn(req).Arguments.ToList();

        var json = args[args.IndexOf("--mcp-config") + 1];
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var server = doc.RootElement.GetProperty("mcpServers").GetProperty("team-permit");
        Assert.Equal("""C:\Tools\team "x"\team.exe""", server.GetProperty("command").GetString());
        Assert.Equal(["permit", "--mcp", "--as", "be-dev"], server.GetProperty("args").EnumerateArray().Select(a => a.GetString()));
    }

    [Fact]
    public void Mcp_tool_timeout_covers_the_permission_timeout()
    {
        var inv = _adapter.BuildTurn(Request(Agent(permissionTimeoutMinutes: 15)));

        Assert.Equal("960000", inv.Environment["MCP_TOOL_TIMEOUT"]);
    }

    [Fact]
    public void A_silent_wait_may_last_as_long_as_the_whole_one()
    {
        // Seen for real: "sent no response or progress for 1800s", while the question was still with the human.
        var agent = Agent(permissionTimeoutMinutes: 120) with { Delegation = new() { Lead = true, LeadTimeoutMinutes = 60 } };

        foreach (var inv in new[] { _adapter.BuildTurn(Request(agent)), _adapter.BuildAttach(Request(agent, create: true)) })
        {
            Assert.True(long.Parse(inv.Environment["MCP_TOOL_TIMEOUT"]) > 180 * 60_000);
            Assert.Equal(inv.Environment["MCP_TOOL_TIMEOUT"], inv.Environment["CLAUDE_CODE_MCP_TOOL_IDLE_TIMEOUT"]);
        }
    }

    [Theory]
    [InlineData(PermissionProfile.Ask)]
    [InlineData(PermissionProfile.Edits)]
    public void With_delegation_every_edit_asks_the_hook_is_set_and_the_time_limit_covers_all_the_phases(PermissionProfile profile)
    {
        var agent = Agent(profile) with { Delegation = new() { Lead = true, LeadTimeoutMinutes = 60, UndoSeconds = 61 } };

        var inv = _adapter.BuildTurn(Request(agent));

        var args = inv.Arguments.ToList();
        Assert.Equal("default", args[args.IndexOf("--permission-mode") + 1]);
        var hook = System.Text.Json.Nodes.JsonNode.Parse(args[args.IndexOf("--settings") + 1])!["hooks"]!["PreToolUse"]![0]!;
        Assert.Equal("*", (string?)hook["matcher"]);
        Assert.StartsWith("'/opt/team/team' permit --claude-hook || printf ", (string?)hook["hooks"]![0]!["command"]);
        Assert.Equal(((60 + 2 + 15 + 1) * 60_000).ToString(), inv.Environment["MCP_TOOL_TIMEOUT"]);
        Assert.Equal("1", inv.Environment["CLAUDE_BASH_MAINTAIN_PROJECT_WORKING_DIR"]);
    }

    [Theory]
    [InlineData(PermissionProfile.ReadOnly)]
    [InlineData(PermissionProfile.Trusted)]
    public void Profiles_without_permit_get_no_hook(PermissionProfile profile) =>
        Assert.DoesNotContain("--settings", _adapter.BuildTurn(Request(Agent(profile, acceptRisk: true) with { Delegation = new() { Lead = true } })).Arguments);

    [Fact]
    public void If_the_hook_cannot_run_the_shell_answers_ask()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        var command = (string)System.Text.Json.Nodes.JsonNode.Parse(AgentTeam.Cli.Runner.Permit.ClaudeHookReply.Settings("/no/such/o'team"))!
            ["hooks"]!["PreToolUse"]![0]!["hooks"]![0]!["command"]!;
        var info = new System.Diagnostics.ProcessStartInfo("sh") { RedirectStandardOutput = true, RedirectStandardError = true };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add(command);
        using var process = System.Diagnostics.Process.Start(info)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        Assert.Equal(0, process.ExitCode);
        Assert.Equal("ask", (string?)System.Text.Json.Nodes.JsonNode.Parse(output)!["hookSpecificOutput"]!["permissionDecision"]);
    }

    [Fact]
    public void Attach_resumes_the_session_interactively_with_the_same_flags()
    {
        var inv = _adapter.BuildAttach(Request(Agent(model: "opus", allow: ["Edit"]), create: true));

        Assert.Equal("/usr/bin/claude", inv.FileName);
        Assert.Equal([
            "--resume", Session,
            "--permission-mode", "default",
            "--allowedTools", .. Base, "Edit",
            "--permission-prompt-tool", "mcp__team-permit__approve",
            "--model", "opus",
            "--mcp-config", McpConfig, "--strict-mcp-config"], inv.Arguments);
        Assert.Equal("960000", inv.Environment["MCP_TOOL_TIMEOUT"]);
    }

    [Theory]
    [InlineData("2.1.341 (Claude Code)", "2.1.341")]
    [InlineData("2.1.0 (Claude Code)\n", "2.1.0")]
    [InlineData("claude 3.0.12-beta.1", "3.0.12")]
    public void ParseVersion_reads_the_version(string output, string expected) =>
        Assert.Equal(Version.Parse(expected), _adapter.ParseVersion(output));

    [Theory]
    [InlineData("")]
    [InlineData("command not found")]
    public void ParseVersion_is_null_when_unreadable(string output) => Assert.Null(_adapter.ParseVersion(output));

    [Fact]
    public void Validate_accepts_any_claude_rule()
    {
        Assert.Empty(_adapter.Validate(Agent(allow: ["Bash(npm run test:*)", "Edit", "mcp__github__get_issue"], deny: ["WebFetch"])));
    }

    [Fact]
    public void Validate_rejects_empty_rules()
    {
        var errors = _adapter.Validate(Agent(allow: ["Edit", " "], deny: [""]));

        Assert.Equal(["allow[1]", "deny[0]"], errors.Select(e => e.Field));
    }

    [Fact]
    public void Summarize_first_turn_is_ok_with_session_and_cost()
    {
        var report = _adapter.Summarize(Recorded("claude-first-turn.jsonl"), [], 0);

        Assert.Equal(TurnOutcome.Ok, report.Outcome);
        Assert.Equal(Session, report.SessionId);
        Assert.Equal(0.0835054m, report.CostUsd);
        Assert.Null(report.Error);
    }

    [Fact]
    public void Summarize_turn_with_a_denied_permission_is_still_ok()
    {
        var report = _adapter.Summarize(Recorded("claude-turn-permission-denied.jsonl"), [], 0);

        Assert.Equal(TurnOutcome.Ok, report.Outcome);
        Assert.Equal(Session, report.SessionId);
        Assert.Equal(0.176085m, report.CostUsd);
    }

    [Fact]
    public void Summarize_error_result_is_failed_with_its_subtype()
    {
        string[] stdout = [
            """{"type":"system","subtype":"init","session_id":"s1"}""",
            """{"type":"result","subtype":"error_max_turns","is_error":true,"session_id":"s1","total_cost_usd":0.5}""",
        ];

        var report = _adapter.Summarize(stdout, [], 1);

        Assert.Equal(TurnOutcome.Failed, report.Outcome);
        Assert.Equal("s1", report.SessionId);
        Assert.Equal(0.5m, report.CostUsd);
        Assert.Contains("error_max_turns", report.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Summarize_non_zero_exit_without_result_is_failed_with_stderr()
    {
        var report = _adapter.Summarize(["""{"type":"system","subtype":"init","session_id":"s1"}"""], ["boom", "Error: something broke"], 1);

        Assert.Equal(TurnOutcome.Failed, report.Outcome);
        Assert.Equal("s1", report.SessionId);
        Assert.Null(report.CostUsd);
        Assert.Contains("exit 1", report.Error, StringComparison.Ordinal);
        Assert.Contains("Error: something broke", report.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Summarize_zero_exit_without_result_is_failed()
    {
        var report = _adapter.Summarize([], [], 0);

        Assert.Equal(TurnOutcome.Failed, report.Outcome);
        Assert.NotNull(report.Error);
    }

    [Theory]
    [InlineData("Invalid API key · Please run /login")]
    [InlineData("Please run /login")]
    [InlineData("""{"type":"error","error":{"type":"authentication_error"}}""")]
    [InlineData("""{"error":"authentication_failed"}""")]
    public void Summarize_auth_errors_are_auth_failed(string line)
    {
        Assert.Equal(TurnOutcome.AuthFailed, _adapter.Summarize([line], [], 1).Outcome);
        Assert.Equal(TurnOutcome.AuthFailed, _adapter.Summarize([], [line], 1).Outcome);
    }

    [Fact]
    public void Summarize_ignores_lines_that_are_not_json()
    {
        string[] stdout = ["not json", "", .. Recorded("claude-first-turn.jsonl")];

        Assert.Equal(TurnOutcome.Ok, _adapter.Summarize(stdout, [], 0).Outcome);
    }

    [Fact]
    public void Describe_the_permission_denied_turn()
    {
        var lines = Recorded("claude-turn-permission-denied.jsonl").Select(_adapter.Describe).OfType<string>().ToList();

        Assert.Equal([
            "tool Bash: echo hello > a.txt",
            "tool ok",
            "tool Bash: rm a.txt",
            "tool error: denied by spike",
            "say: The first command ran: `a.txt` was created with \"hello\" in it. The second command, `rm a.txt`, was blocked by the permission system (\"denied by spike\"), so `a.txt` is still in the working directory. T…",
            "result: success, est. API cost $0.18, 3 turns, 1 denied",
        ], lines);
    }

    [Fact]
    public void Describe_the_first_turn()
    {
        var lines = Recorded("claude-first-turn.jsonl").Select(_adapter.Describe).OfType<string>().ToList();

        Assert.Equal(["say: PONG", "result: success, est. API cost $0.08, 1 turn"], lines);
    }

    [Theory]
    [InlineData("""{"type":"assistant","message":{"content":[{"type":"tool_use","name":"Read","input":{"file_path":"/w/a.cs"}}]}}""", "tool Read: /w/a.cs")]
    [InlineData("""{"type":"assistant","message":{"content":[{"type":"tool_use","name":"Grep","input":{"pattern":"TODO"}}]}}""", "tool Grep: TODO")]
    [InlineData("""{"type":"assistant","message":{"content":[{"type":"tool_use","name":"Task","input":{"x":1}}]}}""", "tool Task: {\"x\":1}")]
    [InlineData("""{"type":"assistant","message":{"content":[{"type":"text","text":"line one\nline two"}]}}""", "say: line one line two")]
    [InlineData("""{"type":"user","message":{"content":[{"type":"tool_result","is_error":true,"content":[{"type":"text","text":"Permission denied"}]}]}}""", "tool error: Permission denied")]
    [InlineData("""{"type":"result","subtype":"error_during_execution","is_error":true,"num_turns":2,"permission_denials":[]}""", "result: error_during_execution, 2 turns")]
    public void Describe_lines(string line, string expected) => Assert.Equal(expected, _adapter.Describe(line));

    [Theory]
    [InlineData("""{"type":"system","subtype":"init","session_id":"s"}""")]
    [InlineData("""{"type":"assistant","message":{"content":[{"type":"thinking","thinking":"hm"}]}}""")]
    [InlineData("not json")]
    [InlineData("")]
    [InlineData("[1,2]")]
    public void Describe_skips_lines_without_news(string line) => Assert.Null(_adapter.Describe(line));

    // Rule safety (adapters.md): a rule is data, never an option or a line break.
    public static TheoryData<string> UnsafeRules => ["--permission-mode=bypassPermissions", "--dangerously-skip-permissions",
        "--allow-all", "-p", "-", "Bash(ls)\n--allow-all", "a\rb", "a\0b", "\u001b[31m", "a\tb"];

    [Theory]
    [MemberData(nameof(UnsafeRules))]
    public void Unsafe_allow_rules_are_invalid_and_never_built(string rule)
    {
        foreach (var profile in Enum.GetValues<PermissionProfile>())
        {
            var agent = Agent(profile, allow: ["Edit", rule], acceptRisk: true);
            Assert.Contains(_adapter.Validate(agent), e => e.Field == "allow[1]");
            Assert.Throws<InvalidOperationException>(() => _adapter.BuildTurn(Request(agent)));
            Assert.Throws<InvalidOperationException>(() => _adapter.BuildAttach(Request(agent)));
        }
    }

    [Theory]
    [MemberData(nameof(UnsafeRules))]
    public void Unsafe_deny_rules_are_invalid_and_never_built(string rule)
    {
        foreach (var profile in Enum.GetValues<PermissionProfile>())
        {
            var agent = Agent(profile, deny: [rule], acceptRisk: true);
            Assert.Contains(_adapter.Validate(agent), e => e.Field == "deny[0]");
            Assert.Throws<InvalidOperationException>(() => _adapter.BuildTurn(Request(agent)));
            Assert.Throws<InvalidOperationException>(() => _adapter.BuildAttach(Request(agent)));
        }
    }

    // Rule safety covers the model too (adapters.md): it is passed as the value of --model.
    public static TheoryData<string> UnsafeModels => ["", "  ", "--permission-mode=bypassPermissions", "--allow-all", "-p", "opus\n--allow-all", "a\0b", "a\tb"];

    [Theory]
    [MemberData(nameof(UnsafeModels))]
    public void Unsafe_models_are_invalid_and_never_built(string model)
    {
        foreach (var profile in Enum.GetValues<PermissionProfile>())
        {
            var agent = Agent(profile, model: model, acceptRisk: true);
            Assert.Contains(_adapter.Validate(agent), e => e.Field == "model");
            Assert.Throws<InvalidOperationException>(() => _adapter.BuildTurn(Request(agent)));
            Assert.Throws<InvalidOperationException>(() => _adapter.BuildAttach(Request(agent)));
        }
    }

    [Theory]
    [InlineData("opus")]
    [InlineData("claude-sonnet-5.5")]
    [InlineData("claude-opus-5-5[1m]")]
    public void Ordinary_models_are_valid(string model) => Assert.Empty(_adapter.Validate(Agent(model: model)));

    [Fact]
    public void Describe_strips_control_and_format_characters()
    {
        const string line = """{"type":"assistant","message":{"content":[{"type":"text","text":"done\u001b[2J \u202Eevil\u200B ok"}]}}""";

        Assert.Equal("say: done [2J evil ok", _adapter.Describe(line));
    }

    [Theory]
    [InlineData("""{"type":"assistant","message":{"content":[{"type":"tool_use","name":"x\u001B[2J\r\nfake line\u202Egnp.exe","input":{"command":"ls"}}]}}""", "tool x [2J fake line gnp.exe: ls")]
    [InlineData("""{"type":"result","subtype":"succ\u001B[2J\ness\u202E","num_turns":1}""", "result: succ [2J ess, 1 turn")]
    public void Describe_flattens_names_and_subtypes_from_the_cli(string line, string expected) =>
        Assert.Equal(expected, _adapter.Describe(line));

    [Fact]
    public void Summarize_error_is_one_line_even_with_a_hostile_subtype()
    {
        var report = _adapter.Summarize(["""{"type":"result","subtype":"err\u001B[2J\nfake","is_error":true}"""], [], 1);

        Assert.Equal("err [2J fake", report.Error);
    }
}
