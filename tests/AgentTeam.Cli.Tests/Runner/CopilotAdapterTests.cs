using AgentTeam.Cli.Runner;
using static AgentTeam.Cli.Tests.Runner.ClaudeAdapterTests;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>GitHub Copilot CLI adapter (specs/005 contracts/adapters.md): arguments per profile and recorded output.</summary>
public class CopilotAdapterTests
{
    const string Session = "e5161762-c951-44d1-a6a0-c9a71229f0f2";
    const string RecordedSession = "aadc651a-0574-4ba3-8e62-c7a0ed34e624";

    readonly CopilotAdapter _adapter = new();

    static AgentSpec Copilot(
        PermissionProfile profile = PermissionProfile.Ask, string? model = null,
        string[]? allow = null, string[]? deny = null, bool acceptRisk = false) =>
        Agent(profile, "copilot", model, allow, deny, acceptRisk);

    static TurnRequest CopilotRequest(AgentSpec agent, bool create = true) => Request(agent, create, "/usr/local/bin/copilot");

    static string[] Turn(params string[] tail) =>
        ["-p", "You have new messages.", "--output-format", "json", "--no-ask-user", $"--session-id={Session}", .. tail];

    [Fact]
    public void Identity_and_minimum_version()
    {
        Assert.Equal("copilot", _adapter.Cli);
        Assert.Equal("copilot", _adapter.ExecutableName);
        Assert.Equal(new Version(1, 0, 100), _adapter.MinimumVersion);
    }

    [Fact]
    public void Ask_turn_allows_the_base_rule_and_the_agent_rules()
    {
        var inv = _adapter.BuildTurn(CopilotRequest(Copilot(allow: ["shell(dotnet build:*)", "shell(dotnet test:*)"])));

        Assert.Equal("/usr/local/bin/copilot", inv.FileName);
        Assert.Equal("/work/shop", inv.WorkingDirectory);
        Assert.Empty(inv.Environment);
        Assert.Equal(Turn(
            "--allow-tool=shell(team:*)", "--allow-tool=shell(dotnet build:*)", "--allow-tool=shell(dotnet test:*)"), inv.Arguments);
    }

    [Fact]
    public void Deny_rules_are_passed_verbatim()
    {
        var inv = _adapter.BuildTurn(CopilotRequest(Copilot(deny: ["shell(git push)", "write(.env)"])));

        Assert.Equal(Turn(
            "--allow-tool=shell(team:*)", "--deny-tool=shell(git push)", "--deny-tool=write(.env)"), inv.Arguments);
    }

    [Fact]
    public void Edits_turn_also_allows_writes()
    {
        var inv = _adapter.BuildTurn(CopilotRequest(Copilot(PermissionProfile.Edits, allow: ["shell(npm test)"])));

        Assert.Equal(Turn(
            "--allow-tool=shell(team:*)", "--allow-tool=write", "--allow-tool=shell(npm test)"), inv.Arguments);
    }

    [Fact]
    public void Readonly_turn_offers_only_read_tools_and_the_team_cli()
    {
        var inv = _adapter.BuildTurn(CopilotRequest(Copilot(PermissionProfile.ReadOnly, allow: ["write"], deny: ["shell(curl)"])));

        Assert.Equal(Turn(
            "--available-tools", "view", "grep", "glob", "bash",
            "--allow-tool=shell(team:*)", "--deny-tool=shell(curl)"), inv.Arguments);
    }

    [Fact]
    public void Trusted_turn_allows_all_but_keeps_deny_rules()
    {
        var inv = _adapter.BuildTurn(CopilotRequest(Copilot(PermissionProfile.Trusted, deny: ["shell(rm)"], acceptRisk: true)));

        Assert.Equal(Turn("--allow-all", "--deny-tool=shell(rm)"), inv.Arguments);
    }

    [Fact]
    public void Trusted_without_accept_risk_is_invalid_and_never_built()
    {
        var agent = Copilot(PermissionProfile.Trusted);

        Assert.Contains(_adapter.Validate(agent), e => e.Field == "acceptRisk");
        Assert.Throws<InvalidOperationException>(() => _adapter.BuildTurn(CopilotRequest(agent)));
        Assert.Throws<InvalidOperationException>(() => _adapter.BuildAttach(CopilotRequest(agent)));
    }

    [Fact]
    public void Later_turns_resume_the_session()
    {
        var args = _adapter.BuildTurn(CopilotRequest(Copilot(), create: false)).Arguments;

        Assert.Equal($"--resume={Session}", args[5]);
        Assert.DoesNotContain(args, a => a.StartsWith("--session-id", StringComparison.Ordinal));
    }

    [Fact]
    public void Model_is_passed_when_set()
    {
        var args = _adapter.BuildTurn(CopilotRequest(Copilot(model: "claude-sonnet-5.5"))).Arguments;

        Assert.Equal(["--model", "claude-sonnet-5.5"], args.TakeLast(2));
        Assert.DoesNotContain("--model", _adapter.BuildTurn(CopilotRequest(Copilot())).Arguments);
    }

    [Fact]
    public void Attach_resumes_the_session_interactively_with_the_same_flags()
    {
        var inv = _adapter.BuildAttach(CopilotRequest(Copilot(model: "gpt-6", allow: ["shell(git)"])));

        Assert.Equal("/usr/local/bin/copilot", inv.FileName);
        Assert.Equal([
            $"--resume={Session}",
            "--allow-tool=shell(team:*)", "--allow-tool=shell(git)",
            "--model", "gpt-6"], inv.Arguments);
    }

    [Theory]
    [InlineData("GitHub Copilot CLI 1.0.117.", "1.0.117")]
    [InlineData("GitHub Copilot CLI 1.0.117.\nRun 'copilot update' to check for updates.\n", "1.0.117")]
    [InlineData("1.0.100", "1.0.100")]
    public void ParseVersion_reads_the_version(string output, string expected) =>
        Assert.Equal(Version.Parse(expected), _adapter.ParseVersion(output));

    [Fact]
    public void ParseVersion_is_null_when_unreadable() => Assert.Null(_adapter.ParseVersion("GitHub Copilot CLI"));

    [Theory]
    [InlineData("shell")]
    [InlineData("shell(git)")]
    [InlineData("shell(git push)")]
    [InlineData("shell(dotnet build:*)")]
    [InlineData("write")]
    [InlineData("write(src/**)")]
    [InlineData("write(~/notes/todo.md)")]
    [InlineData("github-mcp-server")]
    [InlineData("github-mcp-server(get_issue)")]
    [InlineData("My_MCP(my-tool)")]
    public void Validate_accepts_the_permit_subset(string rule) =>
        Assert.Empty(_adapter.Validate(Copilot(allow: [rule])));

    [Theory]
    [InlineData("Bash(git:*)")]
    [InlineData("url(https://github.com)")]
    [InlineData("url")]
    [InlineData("read")]
    [InlineData("read(.env)")]
    [InlineData("memory")]
    [InlineData("shell()")]
    [InlineData("write()")]
    [InlineData("shell(git")]
    [InlineData("shell(git) ")]
    [InlineData("two words")]
    [InlineData("")]
    public void Validate_rejects_allow_rules_outside_the_permit_subset(string rule)
    {
        var errors = _adapter.Validate(Copilot(allow: ["shell(git)", rule]));

        var error = Assert.Single(errors);
        Assert.Equal("allow[1]", error.Field);
        Assert.False(string.IsNullOrWhiteSpace(error.Message));
    }

    [Fact]
    public void Validate_passes_any_non_empty_deny_rule()
    {
        Assert.Empty(_adapter.Validate(Copilot(deny: ["url(https://evil.example)", "read(.env)"])));
        Assert.Equal(["deny[0]"], _adapter.Validate(Copilot(deny: [" "])).Select(e => e.Field));
    }

    [Fact]
    public void Summarize_first_turn_is_ok_with_the_session()
    {
        var report = _adapter.Summarize(Recorded("copilot-first-turn.jsonl"), [], 0);

        Assert.Equal(TurnOutcome.Ok, report.Outcome);
        Assert.Equal(RecordedSession, report.SessionId);
        Assert.Null(report.CostUsd);
        Assert.Null(report.Error);
    }

    [Fact]
    public void Summarize_turn_with_a_hook_denial_is_still_ok()
    {
        var report = _adapter.Summarize(Recorded("copilot-turn-hook-denied.jsonl"), [], 0);

        Assert.Equal(TurnOutcome.Ok, report.Outcome);
        Assert.Equal(RecordedSession, report.SessionId);
    }

    [Fact]
    public void Summarize_result_with_a_non_zero_exit_code_is_failed()
    {
        string[] stdout = ["""{"type":"result","sessionId":"s1","exitCode":3,"usage":{"premiumRequests":1}}"""];

        var report = _adapter.Summarize(stdout, [], 3);

        Assert.Equal(TurnOutcome.Failed, report.Outcome);
        Assert.Equal("s1", report.SessionId);
        Assert.Contains("exit 3", report.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Summarize_non_zero_exit_without_result_is_failed_with_stderr()
    {
        string[] stdout = ["""{"type":"session.start","data":{"sessionId":"s1"}}"""];

        var report = _adapter.Summarize(stdout, ["Error: model unavailable"], 1);

        Assert.Equal(TurnOutcome.Failed, report.Outcome);
        Assert.Equal("s1", report.SessionId);
        Assert.Contains("exit 1", report.Error, StringComparison.Ordinal);
        Assert.Contains("Error: model unavailable", report.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Summarize_session_resume_gives_the_session_when_there_is_no_result()
    {
        string[] stdout = ["""{"type":"session.resume","data":{"sessionId":"s2"}}"""];

        Assert.Equal("s2", _adapter.Summarize(stdout, [], 1).SessionId);
    }

    [Theory]
    [InlineData("Invalid API key")]
    [InlineData("Please run /login")]
    [InlineData("authentication_error")]
    [InlineData("""{"error":"authentication_failed"}""")]
    public void Summarize_auth_errors_are_auth_failed(string line)
    {
        Assert.Equal(TurnOutcome.AuthFailed, _adapter.Summarize([line], [], 1).Outcome);
        Assert.Equal(TurnOutcome.AuthFailed, _adapter.Summarize([], [line], 1).Outcome);
    }

    [Fact]
    public void Describe_the_hook_denied_turn()
    {
        var lines = Recorded("copilot-turn-hook-denied.jsonl").Select(_adapter.Describe).OfType<string>().ToList();

        Assert.Equal([
            "tool bash: echo hello > b.txt",
            "tool ok",
            "tool bash: rm b.txt",
            "tool error: Denied by preToolUse hook: denied by spike",
            "say: The `rm b.txt` command was denied by a preToolUse hook (\"denied by spike\"), so `b.txt` still exists in the working directory. The `echo hello > b.txt` command ran fine. I haven't tried another way to …",
            "result: exit 0, 2 premium requests",
        ], lines);
    }

    [Fact]
    public void Describe_the_first_turn()
    {
        var lines = Recorded("copilot-first-turn.jsonl").Select(_adapter.Describe).OfType<string>().ToList();

        Assert.Equal(["say: PONG", "result: exit 0, 1 premium request"], lines);
    }

    [Theory]
    [InlineData("""{"type":"assistant.message_delta","data":{"deltaContent":"PONG"},"ephemeral":true}""")]
    [InlineData("""{"type":"tool.execution_start","data":{"toolName":"bash","arguments":{"command":"ls"}},"ephemeral":true}""")]
    [InlineData("""{"type":"assistant.message","data":{"content":"","toolRequests":[{"name":"bash"}]}}""")]
    [InlineData("""{"type":"session.start","data":{"sessionId":"s"}}""")]
    [InlineData("""{"type":"user.message","data":{"content":"hi"}}""")]
    [InlineData("not json")]
    [InlineData("")]
    public void Describe_skips_ephemeral_and_quiet_lines(string line) => Assert.Null(_adapter.Describe(line));

    [Theory]
    [InlineData("""{"type":"tool.execution_start","data":{"toolName":"view","arguments":{"path":"/w/a.cs"}}}""", "tool view: /w/a.cs")]
    [InlineData("""{"type":"tool.execution_complete","data":{"success":false}}""", "tool error")]
    [InlineData("""{"type":"result","sessionId":"s","exitCode":1}""", "result: exit 1")]
    public void Describe_lines(string line, string expected) => Assert.Equal(expected, _adapter.Describe(line));

    [Fact]
    public void Registry_finds_each_adapter_by_its_cli()
    {
        Assert.IsType<ClaudeAdapter>(Adapters.Find("claude"));
        Assert.IsType<CopilotAdapter>(Adapters.Find("copilot"));
        Assert.IsType<CodexAdapter>(Adapters.Find("codex"));
        Assert.Null(Adapters.Find("gemini"));
        Assert.Equal(["claude", "copilot", "codex"], Adapters.All.Select(a => a.Cli));
    }

    // Rule safety (adapters.md): a rule is data, never an option or a line break.
    public static TheoryData<string> UnsafeRules => ["--permission-mode=bypassPermissions", "--dangerously-skip-permissions",
        "--allow-all", "-p", "-", "Bash(ls)\n--allow-all", "a\rb", "a\0b", "\u001b[31m", "a\tb"];

    [Theory]
    [MemberData(nameof(UnsafeRules))]
    public void Unsafe_allow_rules_are_invalid_and_never_built(string rule)
    {
        foreach (var profile in Enum.GetValues<PermissionProfile>())
        {
            var agent = Copilot(profile, allow: ["shell(git-lfs)", rule], acceptRisk: true);
            Assert.Contains(_adapter.Validate(agent), e => e.Field == "allow[1]");
            Assert.Throws<InvalidOperationException>(() => _adapter.BuildTurn(CopilotRequest(agent)));
            Assert.Throws<InvalidOperationException>(() => _adapter.BuildAttach(CopilotRequest(agent)));
        }
    }

    [Theory]
    [MemberData(nameof(UnsafeRules))]
    public void Unsafe_deny_rules_are_invalid_and_never_built(string rule)
    {
        foreach (var profile in Enum.GetValues<PermissionProfile>())
        {
            var agent = Copilot(profile, deny: [rule], acceptRisk: true);
            Assert.Contains(_adapter.Validate(agent), e => e.Field == "deny[0]");
            Assert.Throws<InvalidOperationException>(() => _adapter.BuildTurn(CopilotRequest(agent)));
            Assert.Throws<InvalidOperationException>(() => _adapter.BuildAttach(CopilotRequest(agent)));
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
            var agent = Copilot(profile, model: model, acceptRisk: true);
            Assert.Contains(_adapter.Validate(agent), e => e.Field == "model");
            Assert.Throws<InvalidOperationException>(() => _adapter.BuildTurn(CopilotRequest(agent)));
            Assert.Throws<InvalidOperationException>(() => _adapter.BuildAttach(CopilotRequest(agent)));
        }
    }

    [Theory]
    [InlineData("opus")]
    [InlineData("claude-sonnet-5.5")]
    [InlineData("claude-opus-5-5[1m]")]
    public void Ordinary_models_are_valid(string model) => Assert.Empty(_adapter.Validate(Copilot(model: model)));

    [Fact]
    public void Describe_flattens_the_tool_name() =>
        Assert.Equal("tool x [2J fake line gnp.exe: ls", _adapter.Describe(
            """{"type":"tool.execution_start","data":{"toolName":"x\u001B[2J\r\nfake line\u202Egnp.exe","arguments":{"command":"ls"}}}"""));
}
