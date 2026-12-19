using AgentTeam.Cli.Runner;
using static AgentTeam.Cli.Tests.Runner.ClaudeAdapterTests;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>Codex CLI adapter (specs/008-codex-adapter research.md R1-R5): arguments per profile and recorded output.</summary>
public class CodexAdapterTests
{
    const string Thread = "01a28915-2226-7612-a506-f1e03bd9ea70";
    const string Exe = "/usr/local/bin/codex";

    readonly CodexAdapter _adapter = new();

    static AgentSpec Codex(
        PermissionProfile profile = PermissionProfile.Edits, string? model = null, string? effort = null,
        string[]? allow = null, string[]? deny = null, bool acceptRisk = false) =>
        Agent(profile, "codex", model, allow, deny, acceptRisk) with { ReasoningEffort = effort };

    /// <summary>A first turn: the CLI chooses the id, so the request carries none.</summary>
    static TurnRequest First(AgentSpec agent) => Request(agent, create: true, Exe) with { SessionId = "" };

    static TurnRequest Later(AgentSpec agent) => Request(agent, create: false, Exe) with { SessionId = Thread };

    /// <summary>The flags every turn has, in order, for <paramref name="mode"/> (and network for edits).</summary>
    static string[] Flags(string mode, bool network, string? model = null, string? effort = null) =>
    [
        "--json", "--ignore-user-config", "--ignore-rules", "--skip-git-repo-check",
        .. (model is null ? [] : new[] { "-m", model }),
        .. (effort is null ? [] : new[] { "-c", $"model_reasoning_effort={effort}" }),
        "-c", $"sandbox_mode={mode}",
        .. (network ? new[] { "-c", "sandbox_workspace_write.network_access=true" } : []),
        "-c", "approval_policy=never",
    ];

    [Fact]
    public void Identity_minimum_version_and_the_session_id_comes_from_the_cli()
    {
        Assert.Equal("codex", _adapter.Cli);
        Assert.Equal("codex", _adapter.ExecutableName);
        Assert.Equal(new Version(0, 178, 0), _adapter.MinimumVersion);
        Assert.True(_adapter.SessionIdFromCli);
    }

    [Fact]
    public void First_turn_has_no_session_flag_and_runs_in_the_workdir_with_the_prompt_last()
    {
        var inv = _adapter.BuildTurn(First(Codex(PermissionProfile.ReadOnly)));

        Assert.Equal(Exe, inv.FileName);
        Assert.Equal("/work/shop", inv.WorkingDirectory);
        Assert.Empty(inv.Environment);
        Assert.Equal(["exec", .. Flags("read-only", network: false).Take(4), "-C", "/work/shop", .. Flags("read-only", false).Skip(4), "You have new messages."], inv.Arguments);
    }

    [Fact]
    public void Later_turns_resume_the_thread_with_the_same_flags_and_no_folder_option()
    {
        var inv = _adapter.BuildTurn(Later(Codex(PermissionProfile.ReadOnly)));

        Assert.Equal(["exec", "resume", .. Flags("read-only", false), Thread, "You have new messages."], inv.Arguments);
        Assert.DoesNotContain("-C", inv.Arguments);
        Assert.Equal("/work/shop", inv.WorkingDirectory);
    }

    [Theory]
    [InlineData(PermissionProfile.ReadOnly, "read-only", false)]
    [InlineData(PermissionProfile.Ask, "read-only", false)]
    [InlineData(PermissionProfile.Edits, "workspace-write", true)]
    public void Profiles_map_to_the_sandbox_and_the_network(PermissionProfile profile, string mode, bool network)
    {
        var args = _adapter.BuildTurn(Later(Codex(profile))).Arguments;

        Assert.Equal(["exec", "resume", .. Flags(mode, network), Thread, "You have new messages."], args);
    }

    [Fact]
    public void Trusted_runs_without_the_sandbox_only_with_accept_risk()
    {
        var ok = Codex(PermissionProfile.Trusted, acceptRisk: true);
        var args = _adapter.BuildTurn(Later(ok)).Arguments;

        Assert.Equal(["exec", "resume", .. Flags("danger-full-access", false), Thread, "You have new messages."], args);
        var refused = Codex(PermissionProfile.Trusted);
        Assert.Contains(_adapter.Validate(refused), e => e.Field == "acceptRisk");
        Assert.Throws<InvalidOperationException>(() => _adapter.BuildTurn(Later(refused)));
        Assert.Throws<InvalidOperationException>(() => _adapter.BuildAttach(Later(refused)));
    }

    [Fact]
    public void Model_and_reasoning_effort_are_passed_on_first_and_later_turns()
    {
        var agent = Codex(PermissionProfile.Edits, model: "gpt-6.2-sol", effort: "medium");

        var first = _adapter.BuildTurn(First(agent)).Arguments;
        var later = _adapter.BuildTurn(Later(agent)).Arguments;

        Assert.Equal(["exec", .. Flags("workspace-write", true, "gpt-6.2-sol", "medium").Take(4), "-C", "/work/shop",
            .. Flags("workspace-write", true, "gpt-6.2-sol", "medium").Skip(4), "You have new messages."], first);
        Assert.Equal(["exec", "resume", .. Flags("workspace-write", true, "gpt-6.2-sol", "medium"), Thread, "You have new messages."], later);
    }

    [Fact]
    public void Attach_resumes_the_thread_interactively_with_the_sandbox_and_a_human_to_approve()
    {
        var inv = _adapter.BuildAttach(Later(Codex(PermissionProfile.Edits, model: "gpt-6.2-sol", effort: "high")));

        Assert.Equal(Exe, inv.FileName);
        Assert.Equal("/work/shop", inv.WorkingDirectory);
        Assert.Equal([
            "resume", Thread, "-m", "gpt-6.2-sol", "-c", "model_reasoning_effort=high",
            "-c", "sandbox_mode=workspace-write", "-c", "sandbox_workspace_write.network_access=true",
            "-c", "approval_policy=on-request"], inv.Arguments);
    }

    [Theory]
    [InlineData("claude", AgentTeam.Contracts.CliKind.Claude)]
    [InlineData("copilot", AgentTeam.Contracts.CliKind.Copilot)]
    [InlineData("codex", AgentTeam.Contracts.CliKind.Codex)]
    public void A_runner_joins_the_server_with_its_own_cli_kind(string cli, AgentTeam.Contracts.CliKind expected) =>
        Assert.Equal(expected, AgentTeam.Cli.Commands.RunnerCommands.KindOf(cli));

    [Theory]
    [InlineData("codex-cli 0.178.0", "0.178.0")]
    [InlineData("codex-cli 0.178.0\n", "0.178.0")]
    [InlineData("0.200.3", "0.200.3")]
    public void ParseVersion_reads_the_version(string output, string expected) =>
        Assert.Equal(Version.Parse(expected), _adapter.ParseVersion(output));

    [Fact]
    public void ParseVersion_is_null_when_unreadable() => Assert.Null(_adapter.ParseVersion("codex-cli"));

    [Theory]
    [InlineData("minimal")]
    [InlineData("low")]
    [InlineData("medium")]
    [InlineData("high")]
    [InlineData("xhigh")]
    public void Validate_accepts_the_reasoning_efforts(string effort) =>
        Assert.Empty(_adapter.Validate(Codex(effort: effort)));

    [Theory]
    [InlineData("max")]
    [InlineData("")]
    [InlineData("HIGH")]
    [InlineData("-c x=1")]
    public void Validate_refuses_other_reasoning_efforts_naming_the_field(string effort) =>
        Assert.Contains(_adapter.Validate(Codex(effort: effort)), e => e.Field == "reasoningEffort");

    [Theory]
    [InlineData(PermissionProfile.Ask)]
    [InlineData(PermissionProfile.ReadOnly)]
    public void Ask_and_readonly_are_refused_naming_the_field_because_read_only_has_no_network(PermissionProfile profile)
    {
        var error = Assert.Single(_adapter.Validate(Codex(profile)));

        Assert.Equal("permissions", error.Field);
        Assert.Equal("codex agents need permissions edits or trusted: in Codex read-only mode the team CLI cannot reach the server", error.Message);
        Assert.Empty(_adapter.Validate(Codex(PermissionProfile.Edits)));
        Assert.Empty(_adapter.Validate(Codex(PermissionProfile.Trusted, acceptRisk: true)));
    }

    [Fact]
    public void Allow_rules_are_accepted_and_ignored_and_deny_rules_are_refused_naming_the_field()
    {
        Assert.Empty(_adapter.Validate(Codex(allow: ["Bash(git status:*)"])));
        var errors = _adapter.Validate(Codex(deny: ["Bash(rm:*)", "Bash(curl:*)"]));

        Assert.Equal(["deny[0]", "deny[1]"], errors.Select(e => e.Field));
        Assert.All(errors, e => Assert.Contains("Codex", e.Message, StringComparison.Ordinal));
        var args = _adapter.BuildTurn(Later(Codex(allow: ["Bash(git status:*)"]))).Arguments;
        Assert.DoesNotContain(args, a => a.Contains("git status", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("-evil")]
    [InlineData("")]
    public void A_model_that_could_be_an_option_is_invalid(string model) =>
        Assert.Contains(_adapter.Validate(Codex(model: model)), e => e.Field == "model");

    // ---------- recorded output ----------

    [Fact]
    public void SessionIdFrom_reads_thread_started_only()
    {
        var lines = Recorded("codex-first-turn.jsonl");

        Assert.Equal(Thread, _adapter.SessionIdFrom(lines[0]));
        Assert.All(lines.Skip(1), l => Assert.Null(_adapter.SessionIdFrom(l)));
        Assert.Null(_adapter.SessionIdFrom("not json"));
        Assert.Null(_adapter.SessionIdFrom("""{"type":"thread.started"}"""));
    }

    [Fact]
    public void Summarize_a_finished_turn_is_ok_with_its_thread_and_no_cost()
    {
        var report = _adapter.Summarize(Recorded("codex-first-turn.jsonl"), [], 0);

        Assert.Equal(TurnOutcome.Ok, report.Outcome);
        Assert.Equal(Thread, report.SessionId);
        Assert.Null(report.CostUsd);
        Assert.Null(report.Error);
        Assert.Equal(TurnOutcome.Ok, _adapter.Summarize(Recorded("codex-resume-turn.jsonl"), [], 0).Outcome);
    }

    [Fact]
    public void Summarize_without_turn_completed_fails_with_the_exit_and_the_last_stderr_line()
    {
        var report = _adapter.Summarize(Recorded("codex-first-turn.jsonl").Take(5).ToList(), ["warn", "Segmentation fault"], 139);

        Assert.Equal(TurnOutcome.Failed, report.Outcome);
        Assert.Equal(Thread, report.SessionId); // the session exists even though the turn did not finish
        Assert.Equal("exit 139 without a result: Segmentation fault", report.Error);
    }

    [Fact]
    public void Summarize_a_failed_turn_event_gives_its_message()
    {
        string[] stdout = [
            """{"type":"thread.started","thread_id":"t-1"}""",
            """{"type":"turn.started"}""",
            """{"type":"turn.failed","error":{"message":"model not found:\ngpt-9"}}""",
        ];

        var report = _adapter.Summarize(stdout, [], 1);

        Assert.Equal(TurnOutcome.Failed, report.Outcome);
        Assert.Equal("model not found: gpt-9", report.Error);
    }

    [Fact]
    public void Summarize_an_error_event_without_a_turn_completed_is_a_failure_even_with_exit_0()
    {
        string[] stdout = ["""{"type":"thread.started","thread_id":"t-1"}""", """{"type":"error","message":"stream disconnected"}"""];

        var report = _adapter.Summarize(stdout, [], 0);

        Assert.Equal(TurnOutcome.Failed, report.Outcome);
        Assert.Equal("stream disconnected", report.Error);
    }

    [Theory]
    [InlineData("Error: Not logged in. Run `codex login` or set CODEX_API_KEY.")]
    [InlineData("unexpected status 401 Unauthorized: Missing bearer or basic authentication")]
    public void Summarize_an_auth_failure_is_reported_as_one(string stderrLine)
    {
        var report = _adapter.Summarize([], ["Reading additional input from stdin. Close stdin to start the turn.", stderrLine], 1);

        Assert.Equal(TurnOutcome.AuthFailed, report.Outcome);
        Assert.Contains("codex login", report.Error, StringComparison.Ordinal);
    }

    /// <summary>pr-reviewer, 008 finding 3: what a tool printed is not a diagnostic of the CLI.</summary>
    [Theory]
    [InlineData("""{"type":"item.completed","item":{"type":"command_execution","command":"curl x","aggregated_output":"HTTP 401 Unauthorized","exit_code":22}}""")]
    [InlineData("""{"type":"item.completed","item":{"type":"agent_message","text":"the docs say: Not logged in"}}""")]
    public void A_tool_that_printed_an_auth_marker_followed_by_an_unrelated_failure_is_not_an_auth_failure(string toolLine)
    {
        string[] stdout = ["""{"type":"thread.started","thread_id":"t-1"}""", toolLine, """{"type":"turn.failed","error":{"message":"model overloaded"}}"""];

        var report = _adapter.Summarize(stdout, [], 1);

        Assert.Equal(TurnOutcome.Failed, report.Outcome);
        Assert.Equal("model overloaded", report.Error);
    }

    [Fact]
    public void An_error_event_of_the_cli_that_says_401_is_an_auth_failure()
    {
        string[] stdout = ["""{"type":"error","message":"unexpected status 401 Unauthorized: Missing bearer"}""", """{"type":"turn.failed","error":{"message":"unexpected status 401 Unauthorized"}}"""];

        Assert.Equal(TurnOutcome.AuthFailed, _adapter.Summarize(stdout, [], 1).Outcome);
    }

    // ---- the thread id is data from the CLI: never an option (pr-reviewer, 008 finding 2) ---------------------------------------

    [Theory]
    [InlineData("")]
    [InlineData("-c")]
    [InlineData("--dangerously-bypass-approvals-and-sandbox")]
    [InlineData("a b")]
    [InlineData("x\ny")]
    [InlineData("é")]
    public void A_thread_id_that_could_be_an_option_or_is_not_one_token_is_not_adopted(string id)
    {
        var line = System.Text.Json.JsonSerializer.Serialize(new { type = "thread.started", thread_id = id });

        Assert.Null(_adapter.SessionIdFrom(line));
        Assert.Null(_adapter.Summarize([line, """{"type":"turn.completed"}"""], [], 0).SessionId);
        Assert.Throws<InvalidOperationException>(() => _adapter.BuildTurn(Later(Codex(PermissionProfile.Edits)) with { SessionId = id }));
        Assert.Throws<InvalidOperationException>(() => _adapter.BuildAttach(Later(Codex(PermissionProfile.Edits)) with { SessionId = id }));
    }

    [Theory]
    [InlineData("01a28915-2226-7612-a506-f1e03bd9ea70")]
    [InlineData("t-1")]
    public void An_ordinary_thread_id_is_adopted(string id) =>
        Assert.Equal(id, _adapter.SessionIdFrom($$"""{"type":"thread.started","thread_id":"{{id}}"}"""));

    [Fact]
    public void Summarize_exit_0_with_noise_that_looks_like_login_is_not_an_auth_failure()
    {
        var report = _adapter.Summarize(Recorded("codex-first-turn.jsonl"), ["Please login again if this keeps happening"], 0);

        Assert.Equal(TurnOutcome.Ok, report.Outcome);
    }

    [Fact]
    public void Describe_gives_one_readable_line_per_event_and_skips_the_rest()
    {
        var lines = Recorded("codex-first-turn.jsonl");

        var described = lines.Select(_adapter.Describe).ToList();

        Assert.Equal([
            null,                                              // thread.started
            null,                                              // turn.started
            "say: I’ll run `echo hi` now.",                    // agent_message (commentary)
            null,                                              // tool_call exec started (the shell: its command shows below)
            "run: /bin/bash -lc 'echo hi'",                    // command_execution started
            "exit 0: hi",                                      // command_execution completed
            null,                                              // tool_call completed
            "say: PONG",                                       // agent_message (final)
            "result: ok, usage 25108 in / 21975 cached / 44 out",
        ], described);
    }

    [Fact]
    public void Describe_a_failed_command_and_hostile_text_are_one_escaped_line()
    {
        var failed = """{"type":"item.completed","item":{"type":"command_execution","command":"ls /nope","aggregated_output":"ls: cannot access '/nope'\nsecond line","exit_code":2,"status":"failed"}}""";
        var hostile = "{\"type\":\"item.completed\",\"item\":{\"type\":\"agent_message\",\"text\":\"hi\\u001b[31m\\n\\u202eevil\",\"phase\":\"final_answer\"}}";

        Assert.Equal("exit 2: ls: cannot access '/nope'", _adapter.Describe(failed));
        var line = _adapter.Describe(hostile)!;
        Assert.StartsWith("say: hi", line, StringComparison.Ordinal);
        Assert.DoesNotContain(line, c => char.IsControl(c) || c == '\u202e');
    }

    [Fact]
    public void Describe_names_a_tool_call_that_is_not_the_shell()
    {
        var started = """{"type":"item.started","item":{"id":"i","type":"tool_call","tool":"agent-team.send"}}""";
        var completed = """{"type":"item.completed","item":{"id":"i","type":"tool_call","tool":"agent-team.send"}}""";

        Assert.Equal("tool: agent-team.send", _adapter.Describe(started));
        Assert.Null(_adapter.Describe(completed));
    }

    [Fact]
    public void Describe_skips_lines_that_are_not_events() => Assert.All(["", "plain text", "[1]", """{"type":"unknown.event"}"""], l => Assert.Null(_adapter.Describe(l)));
}
