using System.Diagnostics;
using AgentTeam.Cli.Runner;
using AgentTeam.FakeCli;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>
/// Rules every registered <see cref="ICliAdapter"/> must follow (T031, contracts/adapters.md). The theories run over
/// <see cref="Adapters.All"/>: a new adapter is covered as soon as it is registered.
/// </summary>
public sealed class AdapterConformanceTests : IDisposable
{
    private const string Session = "0f1e2d3c-4b5a-4968-8776-655443322110";
    private const string TeamExe = "/opt/agent team/team";
    private const string CliExe = "/usr/local/bin/the-cli";

    /// <summary>Arguments that would switch every permission check off.</summary>
    private static readonly string[] Unsafe =
        ["bypassPermissions", "--dangerously-skip-permissions", "--allow-all", "--allow-all-tools", "--yolo", "danger-full-access"];

    private readonly TempDirs dirs = new();

    public void Dispose() => dirs.Dispose();

    public static TheoryData<string> Clis() => new(Adapters.All.Select(a => a.Cli));

    public static TheoryData<string, PermissionProfile, bool> Matrix()
    {
        var data = new TheoryData<string, PermissionProfile, bool>();
        foreach (var adapter in Adapters.All)
        {
            foreach (var profile in Enum.GetValues<PermissionProfile>())
            {
                data.Add(adapter.Cli, profile, true);
                data.Add(adapter.Cli, profile, false);
            }
        }

        return data;
    }

    public static TheoryData<string, PermissionProfile> NonTrusted()
    {
        var data = new TheoryData<string, PermissionProfile>();
        foreach (var adapter in Adapters.All)
        {
            foreach (var profile in Enum.GetValues<PermissionProfile>().Where(p => p != PermissionProfile.Trusted))
            {
                data.Add(adapter.Cli, profile);
            }
        }

        return data;
    }

    // ---- registry ----------------------------------------------------------------------------------------------

    [Fact]
    public void Registry_has_one_adapter_per_cli_and_finds_each()
    {
        Assert.NotEmpty(Adapters.All);
        Assert.Equal(Adapters.All.Count, Adapters.All.Select(a => a.Cli).Distinct().Count());
        foreach (var adapter in Adapters.All)
        {
            Assert.Same(adapter, Adapters.Find(adapter.Cli));
            Assert.False(string.IsNullOrWhiteSpace(adapter.ExecutableName));
            Assert.DoesNotContain('.', adapter.ExecutableName);
            Assert.True(adapter.MinimumVersion > new Version(0, 0, 0));
        }

        Assert.Null(Adapters.Find("gemini"));
    }

    // ---- invocations -------------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Matrix))]
    public void Invocation_is_a_program_with_an_argument_list_never_a_shell_string(string cli, PermissionProfile profile, bool create)
    {
        var adapter = Adapters.Find(cli)!;
        // Codex has no deny rules (008 R4): the adapter refuses them, so its agent has none.
        var agent = Agent(cli, profile, allow: ["Bash(npm run test:*)"], deny: DenyFor(cli, ["shell(git push)"])) with { Model = "some model", AcceptRisk = true };

        foreach (var invocation in new[] { adapter.BuildTurn(Turn(agent, create, "hello world; rm -rf / && echo \"x\"")), adapter.BuildAttach(Turn(agent, create)) })
        {
            Assert.Equal(CliExe, invocation.FileName);
            Assert.Equal(agent.Workdir, invocation.WorkingDirectory);
            Assert.NotEmpty(invocation.Arguments);
            Assert.All(invocation.Arguments, a => Assert.NotNull(a));
            // a flag never carries another flag in the same argument ("--a x --b y" would be a shell string)
            Assert.DoesNotContain(invocation.Arguments, a => a.StartsWith('-') && a.Contains(" --", StringComparison.Ordinal));
            // (Codex takes "-c key=value" config overrides: its option, not a shell switch.)
            Assert.DoesNotContain(invocation.Arguments, a => a is "/c" or "-Command" || a == "-c" && cli != "codex");
        }

        var turn = adapter.BuildTurn(Turn(agent, create, "hello world; rm -rf / && echo \"x\""));
        Assert.Single(turn.Arguments, "hello world; rm -rf / && echo \"x\"");
        Assert.Contains(turn.Arguments, a => a == "some model");
    }

    [Theory]
    [MemberData(nameof(Matrix))]
    public void Every_profile_yields_explicit_permission_flags(string cli, PermissionProfile profile, bool create)
    {
        var adapter = Adapters.Find(cli)!;
        var agent = Agent(cli, profile) with { AcceptRisk = true };
        var expected = (cli, profile) switch
        {
            ("claude", PermissionProfile.Ask) => "default",
            ("claude", PermissionProfile.Edits) => "acceptEdits",
            ("claude", PermissionProfile.ReadOnly) => "dontAsk",
            ("claude", PermissionProfile.Trusted) => "bypassPermissions",
            ("copilot", PermissionProfile.Ask or PermissionProfile.Edits) => "--allow-tool",
            ("copilot", PermissionProfile.ReadOnly) => "--available-tools",
            ("copilot", PermissionProfile.Trusted) => "--allow-all",
            ("codex", PermissionProfile.Ask or PermissionProfile.ReadOnly) => "sandbox_mode=read-only",
            ("codex", PermissionProfile.Edits) => "sandbox_mode=workspace-write",
            ("codex", PermissionProfile.Trusted) => "sandbox_mode=danger-full-access",
            _ => throw new InvalidOperationException($"conformance: add the explicit flag of {cli}/{profile} to this table"),
        };

        foreach (var args in new[] { adapter.BuildTurn(Turn(agent, create, "p")).Arguments, adapter.BuildAttach(Turn(agent, create)).Arguments })
        {
            Assert.Contains(args, a => a == expected || a.StartsWith(expected + "=", StringComparison.Ordinal));
            if (cli == "claude")
            {
                Assert.Single(args, "--permission-mode");
            }
        }
    }

    [Theory]
    [MemberData(nameof(Matrix))]
    public void Attach_uses_the_same_session_and_flags_as_a_turn(string cli, PermissionProfile profile, bool create)
    {
        var adapter = Adapters.Find(cli)!;
        var agent = Agent(cli, profile, allow: AllowFor(cli), deny: DenyFor(cli, ["Bash(rm:*)"])) with { Model = "m1", AcceptRisk = true };

        var turn = adapter.BuildTurn(Turn(agent, create, "p")).Arguments;
        var attach = adapter.BuildAttach(Turn(agent, create)).Arguments;

        if (cli == "codex")
        {
            // `resume <id>` takes its flags before the id and the id is the CLI's own (008): CodexAdapterTests covers the order.
            Assert.Contains(Session, attach);
            Assert.Contains("resume", attach);
            Assert.DoesNotContain("exec", attach);
            return;
        }

        Assert.DoesNotContain("-p", attach);
        Assert.Contains(attach, a => a.Contains(Session, StringComparison.Ordinal) && a.StartsWith("--resume", StringComparison.Ordinal)
            || a == Session);
        var turnTail = turn.SkipWhile(a => !a.Contains(Session, StringComparison.Ordinal)).Skip(1).ToList();
        var attachTail = attach.SkipWhile(a => !a.Contains(Session, StringComparison.Ordinal)).Skip(1).ToList();
        Assert.Equal(turnTail, attachTail);
    }

    [Theory]
    [MemberData(nameof(Clis))]
    public void Session_is_created_once_then_resumed(string cli)
    {
        var adapter = Adapters.Find(cli)!;
        var agent = Agent(cli, PermissionProfile.Ask);

        if (cli == "codex")
        {
            // The CLI chooses the id (008 R1): the first turn carries none, a later one resumes ours.
            var created = adapter.BuildTurn(Turn(agent, create: true, "p")).Arguments;
            var resumed = adapter.BuildTurn(Turn(agent, create: false, "p")).Arguments;
            Assert.DoesNotContain(Session, created);
            Assert.DoesNotContain("resume", created);
            Assert.Contains("resume", resumed);
            Assert.Contains(Session, resumed);
            return;
        }

        var first = adapter.BuildTurn(Turn(agent, create: true, "p")).Arguments;
        var later = adapter.BuildTurn(Turn(agent, create: false, "p")).Arguments;

        Assert.Contains(first, a => a.StartsWith("--session-id", StringComparison.Ordinal));
        Assert.DoesNotContain(first, a => a.StartsWith("--resume", StringComparison.Ordinal));
        Assert.Contains(later, a => a.StartsWith("--resume", StringComparison.Ordinal));
        Assert.DoesNotContain(later, a => a.StartsWith("--session-id", StringComparison.Ordinal));
        Assert.Contains(first, a => a.EndsWith(Session, StringComparison.Ordinal));
        Assert.Contains(later, a => a.EndsWith(Session, StringComparison.Ordinal));
    }

    // ---- permissions -------------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(NonTrusted))]
    public void No_bypass_unless_trusted(string cli, PermissionProfile profile)
    {
        var adapter = Adapters.Find(cli)!;
        var agent = Agent(cli, profile, allow: AllowFor(cli), deny: DenyFor(cli, ["Bash(rm:*)"])) with { AcceptRisk = true };

        foreach (var create in new[] { true, false })
        {
            AssertSafe(adapter.BuildTurn(Turn(agent, create, "p")).Arguments);
            AssertSafe(adapter.BuildAttach(Turn(agent, create)).Arguments);
        }
    }

    [Theory]
    [MemberData(nameof(Clis))]
    public void Trusted_without_accept_risk_is_invalid_and_never_built(string cli)
    {
        var adapter = Adapters.Find(cli)!;
        var agent = Agent(cli, PermissionProfile.Trusted);

        Assert.Contains(adapter.Validate(agent), e => e.Field == "acceptRisk");
        Assert.Throws<InvalidOperationException>(() => adapter.BuildTurn(Turn(agent, true, "p")));
        Assert.Throws<InvalidOperationException>(() => adapter.BuildAttach(Turn(agent, false)));

        var accepted = agent with { AcceptRisk = true };
        Assert.Empty(adapter.Validate(accepted));
        Assert.Contains(adapter.BuildTurn(Turn(accepted, true, "p")).Arguments, a => Unsafe.Any(u => a.Contains(u, StringComparison.Ordinal)));
    }

    [Theory]
    [MemberData(nameof(NonTrusted))]
    public void Base_team_rule_is_always_allowed(string cli, PermissionProfile profile)
    {
        var adapter = Adapters.Find(cli)!;
        if (cli == "codex")
        {
            return; // no allow-list to put it in: the sandbox decides (008 R3); CodexAdapterTests covers network access
        }

        var agent = Agent(cli, profile);
        // HOTFIX-005: Claude allows only the agent's own `team --as <name>`; Copilot cannot be that narrow (guard in the CLI).
        var rule = cli == "claude" ? $"Bash(team --as {agent.Name} inbox:*)" : "shell(team:*)";

        foreach (var args in new[] { adapter.BuildTurn(Turn(agent, true, "p")).Arguments, adapter.BuildAttach(Turn(agent, false)).Arguments })
        {
            Assert.Contains(args, a => a == rule || a.EndsWith("=" + rule, StringComparison.Ordinal));
        }
    }

    [Theory]
    [MemberData(nameof(Matrix))]
    public void Deny_rules_are_always_passed_verbatim(string cli, PermissionProfile profile, bool create)
    {
        var adapter = Adapters.Find(cli)!;
        string[] deny = cli == "claude" ? ["Bash(git push:*)", "WebFetch"] : ["shell(git push)", "write(secrets/**)"];
        var agent = Agent(cli, profile, deny: deny) with { AcceptRisk = true };

        if (cli == "codex")
        {
            // Codex cannot enforce deny rules (008 R4): refuse them, never build a turn that silently drops one.
            Assert.Contains(adapter.Validate(agent), e => e.Field == "deny[0]");
            Assert.Throws<InvalidOperationException>(() => adapter.BuildTurn(Turn(agent, create, "p")));
            return;
        }


        foreach (var args in new[] { adapter.BuildTurn(Turn(agent, create, "p")).Arguments, adapter.BuildAttach(Turn(agent, create)).Arguments })
        {
            foreach (var rule in deny)
            {
                Assert.Contains(args, a => a == rule || a.EndsWith("=" + rule, StringComparison.Ordinal));
            }
        }
    }

    [Theory]
    [MemberData(nameof(Clis))]
    public void Allow_rules_are_passed_verbatim_for_ask_and_edits(string cli)
    {
        var adapter = Adapters.Find(cli)!;
        foreach (var profile in new[] { PermissionProfile.Ask, PermissionProfile.Edits })
        {
            if (cli == "codex" && profile == PermissionProfile.Ask)
            {
                continue; // refused: read-only has no network for the team CLI (CodexAdapterTests)
            }

            var agent = Agent(cli, profile, allow: AllowFor(cli));
            Assert.Empty(adapter.Validate(agent));
            var args = adapter.BuildTurn(Turn(agent, true, "p")).Arguments;
            if (cli == "codex")
            {
                continue; // allow rules are accepted and ignored: the sandbox is the only limit (008 R3)
            }

            foreach (var rule in agent.Allow)
            {
                Assert.Contains(args, a => a == rule || a.EndsWith("=" + rule, StringComparison.Ordinal));
            }
        }
    }

    /// <summary>Rules that must never reach a CLI (adapters.md "Rule safety").</summary>
    public static TheoryData<string, string, bool> UnsafeRules()
    {
        string[] rules =
        [
            "--permission-mode=bypassPermissions", "--dangerously-skip-permissions", "--allow-all", "-p", "-",
            "Bash(ls)\n--permission-mode=bypassPermissions", "Bash(ls)\r", "Read\0", "Bash(\u001b[31m)", "Bash(a\tb)",
        ];
        var data = new TheoryData<string, string, bool>();
        foreach (var adapter in Adapters.All)
        {
            foreach (var rule in rules)
            {
                data.Add(adapter.Cli, rule, true);
                data.Add(adapter.Cli, rule, false);
            }
        }

        return data;
    }

    /// <summary>
    /// Rules are data, never options (adapters.md "Rule safety", found by this suite): otherwise
    /// `allow: ["--permission-mode=bypassPermissions"]` ends Claude's variadic `--allowedTools` and becomes a flag.
    /// </summary>
    [Theory]
    [MemberData(nameof(UnsafeRules))]
    public void A_rule_that_is_an_option_or_has_control_characters_is_invalid_and_never_built(string cli, string rule, bool asAllow)
    {
        var adapter = Adapters.Find(cli)!;
        if (cli == "codex" && asAllow)
        {
            return; // allow rules never reach Codex's arguments, so they cannot become options
        }

        foreach (var profile in Enum.GetValues<PermissionProfile>())
        {
            var agent = Agent(cli, profile, allow: asAllow ? ["Read", rule] : [], deny: asAllow ? [] : ["Read", rule]) with { AcceptRisk = true };
            var field = asAllow ? "allow[1]" : "deny[1]";

            Assert.Contains(adapter.Validate(agent), e => e.Field == field);
            Assert.Throws<InvalidOperationException>(() => adapter.BuildTurn(Turn(agent, true, "p")));
            Assert.Throws<InvalidOperationException>(() => adapter.BuildTurn(Turn(agent, false, "p")));
            Assert.Throws<InvalidOperationException>(() => adapter.BuildAttach(Turn(agent, false)));
        }
    }

    public static TheoryData<string, string> UnsafeModels()
    {
        string[] models = ["", "  ", "--permission-mode=bypassPermissions", "--allow-all", "-p", "opus\n--yolo", "opus\0", "op\tus"];
        var data = new TheoryData<string, string>();
        foreach (var adapter in Adapters.All)
        {
            foreach (var model in models)
            {
                data.Add(adapter.Cli, model);
            }
        }

        return data;
    }

    /// <summary>adapters.md "Rule safety" applies to `model` too: it follows `--model` and must never be read as an option.</summary>
    [Theory]
    [MemberData(nameof(UnsafeModels))]
    public void A_model_that_is_empty_an_option_or_has_control_characters_is_invalid_and_never_built(string cli, string model)
    {
        var adapter = Adapters.Find(cli)!;
        foreach (var profile in Enum.GetValues<PermissionProfile>())
        {
            var agent = Agent(cli, profile) with { Model = model, AcceptRisk = true };

            Assert.Contains(adapter.Validate(agent), e => e.Field == "model");
            Assert.Throws<InvalidOperationException>(() => adapter.BuildTurn(Turn(agent, true, "p")));
            Assert.Throws<InvalidOperationException>(() => adapter.BuildAttach(Turn(agent, false)));
        }
    }

    [Theory]
    [MemberData(nameof(Clis))]
    public void Ordinary_models_stay_valid_and_absent_model_adds_no_flag(string cli)
    {
        var adapter = Adapters.Find(cli)!;
        foreach (var model in new[] { "opus", "claude-sonnet-5.5", "gpt-5.1-codex", "claude-opus-5-5[1m]" })
        {
            var agent = Agent(cli, PermissionProfile.Edits) with { Model = model };
            Assert.Empty(adapter.Validate(agent));
            var args = adapter.BuildTurn(Turn(agent, true, "p")).Arguments;
            Assert.Contains(args, a => a == model || a == "--model=" + model);
        }

        var none = adapter.BuildTurn(Turn(Agent(cli, PermissionProfile.Ask), true, "p")).Arguments;
        Assert.DoesNotContain(none, a => a.StartsWith("--model", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Clis))]
    public void Rules_with_dashes_inside_spaces_and_globs_stay_valid(string cli)
    {
        var adapter = Adapters.Find(cli)!;
        if (cli == "codex")
        {
            return; // deny rules are refused (008 R4) and allow rules ignored: nothing to pass through
        }

        string[] rules = cli == "claude"
            ? ["Bash(git log --oneline:*)", "Bash(./scripts/check.sh --browser)", "Edit(src/**/*.cs)", "mcp__srv__tool-name"]
            : ["shell(git log --oneline:*)", "shell(./scripts/check.sh)", "write(src/**/*.cs)", "my-server(tool-name)"];
        var agent = Agent(cli, PermissionProfile.Ask, allow: rules, deny: rules);

        Assert.Empty(adapter.Validate(agent));
        var args = adapter.BuildTurn(Turn(agent, true, "p")).Arguments;
        foreach (var rule in rules)
        {
            Assert.Contains(args, a => a == rule || a.EndsWith("=" + rule, StringComparison.Ordinal));
        }
    }

    [Theory]
    [MemberData(nameof(Clis))]
    public void Blank_rules_are_invalid(string cli)
    {
        var adapter = Adapters.Find(cli)!;

        Assert.Contains(adapter.Validate(Agent(cli, PermissionProfile.Ask, allow: [" "])), e => e.Field == "allow[0]");
        Assert.Contains(adapter.Validate(Agent(cli, PermissionProfile.Ask, deny: [""])), e => e.Field == "deny[0]");
    }

    // ---- against the fake CLI (process, recorded output) -------------------------------------------------------

    [Theory]
    [MemberData(nameof(Clis))]
    public async Task Fake_cli_version_parses_and_meets_the_minimum(string cli)
    {
        using var fake = FakeCliPath.Create(cli);
        var adapter = Adapters.Find(cli)!;

        var (_, stdout, _) = await RunAsync(fake, fake.ExecutablePath(cli), ["--version"], dirs.Project);
        var version = adapter.ParseVersion(string.Join('\n', stdout));

        Assert.NotNull(version);
        Assert.True(version >= adapter.MinimumVersion, $"{version} < {adapter.MinimumVersion}");
        Assert.Null(adapter.ParseVersion("command not found"));
    }

    [Theory]
    [MemberData(nameof(Clis))]
    public async Task A_built_turn_runs_against_the_fake_and_summarizes_ok_with_our_session(string cli)
    {
        using var fake = FakeCliPath.Create(cli);
        var adapter = Adapters.Find(cli)!;
        var agent = Agent(cli, PermissionProfile.Edits, allow: AllowFor(cli), deny: DenyFor(cli, ["Bash(rm:*)"])) with { Model = "m1" };

        foreach (var create in new[] { true, false })
        {
            var invocation = adapter.BuildTurn(Turn(agent, create, "Read TEAM.md and follow it.") with { CliExecutable = fake.ExecutablePath(cli) });
            var (exit, stdout, stderr) = await RunAsync(fake, invocation.FileName, invocation.Arguments, invocation.WorkingDirectory, invocation.Environment);

            var report = adapter.Summarize(stdout, stderr, exit);
            Assert.Equal(TurnOutcome.Ok, report.Outcome);
            if (cli == "codex" && create)
            {
                // The CLI chose the id: the runner reads it from the stream as it comes (SessionIdFrom).
                Assert.Contains(stdout, line => adapter.SessionIdFrom(line) is { Length: > 0 });
                continue;
            }

            Assert.Equal(Session, report.SessionId);
            Assert.All(stdout, line => adapter.Describe(line));
            Assert.Contains(stdout, line => adapter.Describe(line)?.StartsWith("result", StringComparison.Ordinal) == true);
        }

        var starts = fake.ReadLog().Where(r => r.Event == "start").ToList();
        Assert.Equal(2, starts.Count);
        Assert.All(starts, s => Assert.Equal(Path.GetFullPath(dirs.Project), Path.GetFullPath(s.Cwd)));
        if (cli == "claude")
        {
            Assert.All(starts, s => Assert.Equal("960000", s.Env["MCP_TOOL_TIMEOUT"]));
        }
    }

    [Theory]
    [MemberData(nameof(Clis))]
    public async Task Fake_failures_map_to_outcomes(string cli)
    {
        using var fake = FakeCliPath.Create(cli);
        var adapter = Adapters.Find(cli)!;
        var invocation = adapter.BuildTurn(Turn(Agent(cli, PermissionProfile.Ask), true, "p") with { CliExecutable = fake.ExecutablePath(cli) });

        var auth = await RunAsync(fake, invocation.FileName, invocation.Arguments, invocation.WorkingDirectory,
            Merge(invocation.Environment, "FAKE_CLI_AUTH_ERROR", "1"));
        Assert.Equal(TurnOutcome.AuthFailed, adapter.Summarize(auth.Out, auth.Err, auth.Exit).Outcome);

        var crash = await RunAsync(fake, invocation.FileName, invocation.Arguments, invocation.WorkingDirectory,
            Merge(Merge(invocation.Environment, "FAKE_CLI_SCRIPT", WriteScript("{\"fake\":\"stderr\",\"text\":\"boom\"}")), "FAKE_CLI_EXIT", "1"));
        var failed = adapter.Summarize(crash.Out, crash.Err, crash.Exit);
        Assert.Equal(TurnOutcome.Failed, failed.Outcome);
        Assert.False(string.IsNullOrWhiteSpace(failed.Error));
    }

    [Theory]
    [MemberData(nameof(Clis))]
    public void Describe_never_throws_on_any_recorded_or_odd_line(string cli)
    {
        var adapter = Adapters.Find(cli)!;
        var lines = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Runner", "Recorded"), "*.jsonl")
            .SelectMany(File.ReadAllLines)
            .Concat(["", "   ", "not json", "[1,2]", "{}", "null", "{\"type\":null}", "{\"type\":\"result\"}", "{\"type\":\"assistant\",\"message\":5}"]);

        foreach (var line in lines)
        {
            var text = adapter.Describe(line);
            Assert.True(text is null || (text.Length > 0 && !text.Contains('\n', StringComparison.Ordinal)), $"'{text}' from {line}");
        }

        Assert.Equal(TurnOutcome.Failed, adapter.Summarize([], [], 1).Outcome);
        Assert.Equal(TurnOutcome.Failed, adapter.Summarize(["garbage"], ["oops"], 0).Outcome);
    }

    /// <summary>
    /// `team logs` prints Describe's text to a terminal: nothing coming from the CLI output (text, tool names, arguments,
    /// errors) may carry control or Unicode format characters (ESC sequences, line breaks, bidi overrides, zero-width).
    /// </summary>
    [Theory]
    [MemberData(nameof(Clis))]
    public void Describe_output_never_holds_control_or_format_characters(string cli)
    {
        var adapter = Adapters.Find(cli)!;
        var evil = System.Text.Json.JsonSerializer.Serialize("x\u001b[2J\r\nfake line\u202Egnp.exe\u200B\u0000")[1..^1]; // JSON-escaped, quotes removed
        string[] lines = cli == "codex"
            ?
            [
                "{\"type\":\"item.completed\",\"item\":{\"type\":\"agent_message\",\"text\":\"" + evil + "\"}}",
                "{\"type\":\"item.started\",\"item\":{\"type\":\"command_execution\",\"command\":\"" + evil + "\"}}",
                "{\"type\":\"item.completed\",\"item\":{\"type\":\"command_execution\",\"exit_code\":1,\"aggregated_output\":\"" + evil + "\"}}",
                "{\"type\":\"item.started\",\"item\":{\"type\":\"tool_call\",\"tool\":\"" + evil + "\"}}",
            ]
            : cli == "claude"
            ?
            [
                "{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"" + evil + "\"}]}}",
                "{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"tool_use\",\"name\":\"" + evil + "\",\"input\":{\"command\":\"" + evil + "\"}}]}}",
                "{\"type\":\"user\",\"message\":{\"content\":[{\"type\":\"tool_result\",\"is_error\":true,\"content\":\"" + evil + "\"}]}}",
                "{\"type\":\"result\",\"subtype\":\"" + evil + "\",\"total_cost_usd\":0.1}",
            ]
            :
            [
                "{\"type\":\"assistant.message\",\"data\":{\"content\":\"" + evil + "\"}}",
                "{\"type\":\"tool.execution_start\",\"data\":{\"toolName\":\"" + evil + "\",\"arguments\":{\"command\":\"" + evil + "\"}}}",
                "{\"type\":\"tool.execution_complete\",\"data\":{\"success\":false,\"error\":{\"message\":\"" + evil + "\"}}}",
            ];

        foreach (var line in lines)
        {
            var text = adapter.Describe(line);
            Assert.NotNull(text);
            Assert.False(text.Any(c => char.IsControl(c) || System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format),
                $"{cli}: '{text}' from {line}");
        }
    }

    // ---- helpers -----------------------------------------------------------------------------------------------

    private AgentSpec Agent(string cli, PermissionProfile profile, string[]? allow = null, string[]? deny = null) => new()
    {
        Name = "dev-1",
        Role = "dev",
        Cli = cli,
        Workdir = dirs.Project,
        Permissions = profile,
        Allow = allow ?? [],
        Deny = deny ?? [],
    };

    private static string[] DenyFor(string cli, string[] rules) => cli == "codex" ? [] : rules;

    private static string[] AllowFor(string cli) => cli == "claude"
        ? ["Bash(dotnet test:*)", "Edit(src/**)"]
        : ["shell(dotnet test:*)", "write(src/**)"];

    private static TurnRequest Turn(AgentSpec agent, bool create, string prompt = "") => new()
    {
        Agent = agent,
        SessionId = Session,
        CreateSession = create,
        Prompt = prompt,
        TeamExecutable = TeamExe,
        CliExecutable = CliExe,
    };

    private static void AssertSafe(IReadOnlyList<string> args) =>
        Assert.DoesNotContain(args, a => Unsafe.Any(u => a == u || a.StartsWith(u + "=", StringComparison.Ordinal) || a == "bypassPermissions"));

    private string WriteScript(params string[] lines)
    {
        var path = Path.Combine(dirs.Root, Guid.NewGuid().ToString("N") + ".jsonl");
        File.WriteAllLines(path, lines);
        return path;
    }

    private static Dictionary<string, string> Merge(IReadOnlyDictionary<string, string> env, string key, string value) =>
        new(env) { [key] = value };

    private static async Task<(int Exit, string[] Out, string[] Err)> RunAsync(
        FakeCliPath fake, string program, IEnumerable<string> args, string cwd, IReadOnlyDictionary<string, string>? env = null)
    {
        var psi = new ProcessStartInfo(program)
        {
            WorkingDirectory = cwd,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };
        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        foreach (var (key, value) in fake.Environment.Concat(env ?? new Dictionary<string, string>()))
        {
            psi.Environment[key] = value;
        }

        using var process = Process.Start(psi)!;
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await process.WaitForExitAsync(timeout.Token);
        static string[] Lines(string s) => s.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToArray();
        return (process.ExitCode, Lines(await stdout), Lines(await stderr));
    }
}
