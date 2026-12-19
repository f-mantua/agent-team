using System.Diagnostics;
using System.Text.Json;
using AgentTeam.FakeCli;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>The fake `claude` / `copilot` used by the runner, process host and E2E tests (T030).</summary>
public sealed class FakeCliTests : IDisposable
{
    private const string NewSession = "11111111-2222-4333-8444-555555555555";
    private const string ClaudeRecordedSession = "e5161762-c951-44d1-a6a0-c9a71229f0f2";
    private const string CopilotRecordedSession = "aadc651a-0574-4ba3-8e62-c7a0ed34e624";

    private readonly FakeCliPath fake = FakeCliPath.Create();
    private readonly TempDirs dirs = new();

    public void Dispose()
    {
        fake.Dispose();
        dirs.Dispose();
    }

    [Fact]
    public void Shims_are_on_a_temporary_path_for_both_clis()
    {
        foreach (var cli in new[] { "claude", "copilot" })
        {
            var shim = fake.ExecutablePath(cli);
            Assert.True(File.Exists(shim), shim);
            Assert.Equal(fake.Directory, Path.GetDirectoryName(shim));
            Assert.Equal(cli, Path.GetFileNameWithoutExtension(shim));
            if (OperatingSystem.IsWindows())
            {
                Assert.Equal(".cmd", Path.GetExtension(shim));
            }
            else
            {
                Assert.True(File.GetUnixFileMode(shim).HasFlag(UnixFileMode.UserExecute));
            }
        }

        Assert.StartsWith(fake.Directory + Path.PathSeparator, fake.PathVariable, StringComparison.Ordinal);
        Assert.Equal(fake.PathVariable, fake.Environment["PATH"]);
        Assert.Equal(fake.LogFile, fake.Environment["FAKE_CLI_LOG"]);
    }

    [Fact]
    public async Task Found_by_name_on_the_path()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "uses sh");
        var psi = new ProcessStartInfo("sh") { ArgumentList = { "-c", "claude --version && copilot --version" } };
        var result = await RunAsync(psi);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(["2.1.341 (Claude Code)", "GitHub Copilot CLI 1.0.117."], result.Out);
    }

    [Theory]
    [InlineData("claude", "2.1.341 (Claude Code)")]
    [InlineData("copilot", "GitHub Copilot CLI 1.0.117.")]
    public async Task Version_has_the_real_format(string cli, string expected)
    {
        var result = await RunFakeAsync(cli, ["--version"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal([expected], result.Out);
    }

    [Fact]
    public async Task Version_can_be_overridden()
    {
        var result = await RunFakeAsync("claude", ["--version"], new() { ["FAKE_CLI_VERSION"] = "2.0.9" });

        Assert.Equal(["2.0.9 (Claude Code)"], result.Out);
    }

    [Fact]
    public async Task Records_argv_cwd_and_selected_environment()
    {
        string[] args = ["-p", "do it", "--session-id", NewSession, "--mcp-config", """{"mcpServers":{"x":{"command":"a b","args":["--as","dev"]}}}"""];
        var env = new Dictionary<string, string?>
        {
            ["TEAM_AGENT"] = "dev-1",
            ["AGENT_TEAM_RUNNER"] = "1",
            ["AGENT_TEAM_PROJECT"] = "P1",
            ["MCP_TOOL_TIMEOUT"] = "960000",
            ["FAKE_CLI_ENV"] = "MY_EXTRA",
            ["MY_EXTRA"] = "x y",
            // Not from the caller: a test run inside a `team up` session inherits AGENT_TEAM_SERVER (T-22).
            ["AGENT_TEAM_SERVER"] = null,
        };

        await RunFakeAsync("claude", args, env);

        var start = Assert.Single(fake.ReadLog(), r => r.Event == "start");
        Assert.Equal("claude", start.Cli);
        Assert.Equal(args, start.Argv);
        Assert.Equal(Normalize(dirs.Project), Normalize(start.Cwd));
        Assert.True(start.Pid > 0);
        Assert.Equal("dev-1", start.Env["TEAM_AGENT"]);
        Assert.Equal("1", start.Env["AGENT_TEAM_RUNNER"]);
        Assert.Equal("P1", start.Env["AGENT_TEAM_PROJECT"]);
        Assert.Equal("960000", start.Env["MCP_TOOL_TIMEOUT"]);
        Assert.Equal("x y", start.Env["MY_EXTRA"]);
        Assert.True(start.Env.ContainsKey("AGENT_TEAM_SERVER"));
        Assert.Null(start.Env["AGENT_TEAM_SERVER"]);
        var exit = Assert.Single(fake.ReadLog(), r => r.Event == "exit");
        Assert.Equal(0, exit.ExitCode);
    }

    [Fact]
    public async Task Every_invocation_is_appended_to_the_log()
    {
        await RunFakeAsync("claude", ["--version"]);
        await RunFakeAsync("copilot", ["--version"]);

        Assert.Equal(["claude", "copilot"], fake.ReadLog().Where(r => r.Event == "start").Select(r => r.Cli));
    }

    /// <summary>Regression: fakes started together (team up: claude and copilot --version) must not overwrite each other's records.</summary>
    [Fact]
    public async Task Fakes_writing_at_the_same_time_keep_every_record_whole()
    {
        var runs = Enumerable.Range(0, 20).Select(i => RunFakeAsync(i % 2 == 0 ? "claude" : "copilot", ["--version"])).ToList();
        var reading = Task.Run(async () =>
        {
            while (!runs.All(r => r.IsCompleted))
            {
                _ = fake.ReadLog(); // never a torn record, even mid-write
                await Task.Delay(1);
            }
        });
        await Task.WhenAll(runs);
        await reading;

        var log = fake.ReadLog();
        Assert.Equal(20, log.Count(r => r.Event == "start"));
        Assert.Equal(20, log.Count(r => r.Event == "exit"));
        Assert.Equal(20, log.Select(r => r.Pid).Distinct().Count());
    }

    [Fact]
    public async Task Claude_turn_replays_the_first_turn_recording_with_our_session_id()
    {
        var result = await RunFakeAsync("claude", ["-p", "hi", "--output-format", "stream-json", "--verbose", "--session-id", NewSession]);

        Assert.Equal(0, result.ExitCode);
        var recorded = ReadRecording("claude-first-turn.jsonl");
        Assert.Equal(recorded.Length, result.Out.Length);
        Assert.All(result.Out, line => Assert.DoesNotContain(ClaudeRecordedSession, line, StringComparison.Ordinal));
        using var init = JsonDocument.Parse(result.Out[0]);
        Assert.Equal(NewSession, init.RootElement.GetProperty("session_id").GetString());
        using var last = JsonDocument.Parse(result.Out[^1]);
        Assert.Equal("result", last.RootElement.GetProperty("type").GetString());
        Assert.Equal(NewSession, last.RootElement.GetProperty("session_id").GetString());
    }

    [Fact]
    public async Task Claude_resume_uses_the_resumed_session_id()
    {
        var result = await RunFakeAsync("claude", ["-p", "hi", "--resume", NewSession]);

        using var init = JsonDocument.Parse(result.Out[0]);
        Assert.Equal(NewSession, init.RootElement.GetProperty("session_id").GetString());
    }

    [Theory]
    [InlineData("--session-id=")]
    [InlineData("--resume=")]
    public async Task Copilot_turn_replays_the_first_turn_recording_with_our_session_id(string sessionFlag)
    {
        var result = await RunFakeAsync("copilot", ["-p", "hi", "--output-format", "json", "--no-ask-user", sessionFlag + NewSession]);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(ReadRecording("copilot-first-turn.jsonl").Length, result.Out.Length);
        Assert.All(result.Out, line => Assert.DoesNotContain(CopilotRecordedSession, line, StringComparison.Ordinal));
        using var start = JsonDocument.Parse(result.Out[0]);
        Assert.Equal(NewSession, start.RootElement.GetProperty("data").GetProperty("sessionId").GetString());
        using var last = JsonDocument.Parse(result.Out[^1]);
        Assert.Equal(NewSession, last.RootElement.GetProperty("sessionId").GetString());
    }

    [Fact]
    public async Task Script_file_is_replayed_with_placeholders_and_the_recorded_id_replaced()
    {
        var script = Path.Combine(dirs.Root, "turn.jsonl");
        File.WriteAllLines(script,
        [
            "{\"type\":\"system\",\"subtype\":\"init\",\"session_id\":\"" + ClaudeRecordedSession + "\"}",
            "{\"type\":\"assistant\",\"text\":\"I am {{AGENT}} in {{SESSION_ID}}\"}",
            "",
            "{\"type\":\"result\",\"session_id\":\"" + ClaudeRecordedSession + "\"}",
        ]);

        var result = await RunFakeAsync("claude", ["-p", "x", "--session-id", NewSession],
            new() { ["FAKE_CLI_SCRIPT"] = script, ["TEAM_AGENT"] = "dev-1" });

        Assert.Equal(3, result.Out.Length);
        Assert.Contains("\"session_id\":\"" + NewSession + "\"", result.Out[0], StringComparison.Ordinal);
        Assert.Contains("I am dev-1 in " + NewSession, result.Out[1], StringComparison.Ordinal);
        Assert.Contains(NewSession, result.Out[2], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Script_directory_picks_the_agent_file_then_the_cli_file()
    {
        var folder = dirs.NewDir("scripts");
        File.WriteAllText(Path.Combine(folder, "dev-1.jsonl"), "{\"who\":\"dev-1\"}\n");
        File.WriteAllText(Path.Combine(folder, "claude.jsonl"), "{\"who\":\"claude\"}\n");

        var dev = await RunFakeAsync("claude", ["-p", "x"], new() { ["FAKE_CLI_SCRIPT"] = folder, ["TEAM_AGENT"] = "dev-1" });
        var other = await RunFakeAsync("claude", ["-p", "x"], new() { ["FAKE_CLI_SCRIPT"] = folder, ["TEAM_AGENT"] = "tester" });
        var copilot = await RunFakeAsync("copilot", ["-p", "x"], new() { ["FAKE_CLI_SCRIPT"] = folder, ["TEAM_AGENT"] = "tester" });

        Assert.Equal(["{\"who\":\"dev-1\"}"], dev.Out);
        Assert.Equal(["{\"who\":\"claude\"}"], other.Out);
        Assert.Equal(ReadRecording("copilot-first-turn.jsonl").Length, copilot.Out.Length);
    }

    [Fact]
    public async Task Script_directives_write_stderr_sleep_and_exit()
    {
        var script = Path.Combine(dirs.Root, "turn.jsonl");
        File.WriteAllLines(script,
        [
            "{\"type\":\"a\"}",
            "{\"fake\":\"stderr\",\"text\":\"warning: slow\"}",
            "{\"fake\":\"sleep\",\"ms\":300}",
            "{\"fake\":\"exit\",\"code\":4}",
            "{\"type\":\"never\"}",
        ]);

        var watch = Stopwatch.StartNew();
        var result = await RunFakeAsync("claude", ["-p", "x"], new() { ["FAKE_CLI_SCRIPT"] = script });

        Assert.True(watch.ElapsedMilliseconds >= 300);
        Assert.Equal(4, result.ExitCode);
        Assert.Equal(["{\"type\":\"a\"}"], result.Out);
        Assert.Contains("warning: slow", result.Err, StringComparison.Ordinal);
        Assert.Equal(4, Assert.Single(fake.ReadLog(), r => r.Event == "exit").ExitCode);
    }

    [Fact]
    public async Task Exec_directive_runs_a_command_with_expanded_variables_and_records_it()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "uses sh");
        var marker = Path.Combine(dirs.Root, "marker.txt");
        var script = Path.Combine(dirs.Root, "turn.jsonl");
        File.WriteAllLines(script,
        [
            "{\"fake\":\"exec\",\"argv\":[\"sh\",\"-c\",\"cat > \\\"$0\\\"; echo ran-$1\",\"" + marker.Replace("\\", "\\\\", StringComparison.Ordinal) + "\",\"${TEAM_AGENT}\"],\"stdin\":\"{{SESSION_ID}}\"}",
            "{\"type\":\"done\"}",
        ]);

        var result = await RunFakeAsync("claude", ["-p", "x", "--session-id", NewSession],
            new() { ["FAKE_CLI_SCRIPT"] = script, ["TEAM_AGENT"] = "dev-1" });

        Assert.Equal(["{\"type\":\"done\"}"], result.Out);
        Assert.Equal(NewSession, File.ReadAllText(marker));
        var exec = Assert.Single(fake.ReadLog(), r => r.Event == "exec");
        Assert.Equal(0, exec.ExitCode);
        Assert.Equal("ran-dev-1", exec.Stdout?.Trim());
        Assert.Equal("dev-1", exec.ExecArgv?[^1]);
    }

    [Fact]
    public async Task Exit_code_option_applies_after_the_replay()
    {
        var result = await RunFakeAsync("claude", ["-p", "x", "--session-id", NewSession], new() { ["FAKE_CLI_EXIT"] = "3" });

        Assert.Equal(3, result.ExitCode);
        Assert.Equal(ReadRecording("claude-first-turn.jsonl").Length, result.Out.Length);
    }

    [Theory]
    [InlineData("claude")]
    [InlineData("copilot")]
    public async Task Auth_error_option_prints_a_contract_auth_string_and_fails(string cli)
    {
        var result = await RunFakeAsync(cli, ["-p", "x"], new() { ["FAKE_CLI_AUTH_ERROR"] = "1" });

        Assert.NotEqual(0, result.ExitCode);
        var all = string.Join('\n', result.Out) + "\n" + result.Err;
        Assert.Contains(new[] { "Invalid API key", "Please run /login", "authentication_error", "\"error\":\"authentication_failed\"" },
            s => all.Contains(s, StringComparison.Ordinal));
        Assert.DoesNotContain(result.Out, l => l.Contains("\"subtype\":\"success\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sleep_option_holds_the_turn_after_the_first_line()
    {
        var watch = Stopwatch.StartNew();
        var result = await RunFakeAsync("claude", ["-p", "x"], new() { ["FAKE_CLI_SLEEP_MS"] = "500" });

        Assert.True(watch.ElapsedMilliseconds >= 500);
        Assert.Equal(0, result.ExitCode);
    }

    [Fact]
    public async Task Interactive_attach_records_and_exits_without_output()
    {
        var result = await RunFakeAsync("copilot", ["--resume=" + NewSession, "--allow-tool", "shell(team:*)"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Out);
        Assert.Equal(["--resume=" + NewSession, "--allow-tool", "shell(team:*)"], Assert.Single(fake.ReadLog(), r => r.Event == "start").Argv);
    }

    [Fact]
    public async Task Sigint_ends_the_turn_and_is_recorded()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "POSIX signal");
        using var process = StartFake("claude", ["-p", "x"], new() { ["FAKE_CLI_SLEEP_MS"] = "60000" });
        await process.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken); // init line: the turn is running

        await SignalAsync(process.Id, "INT");

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await process.WaitForExitAsync(timeout.Token);
        Assert.Equal(130, process.ExitCode);
        Assert.Contains(fake.ReadLog(), r => r.Event == "sigint");
    }

    [Fact]
    public async Task Sigint_can_be_ignored()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "POSIX signal");
        using var process = StartFake("claude", ["-p", "x"], new() { ["FAKE_CLI_SLEEP_MS"] = "60000", ["FAKE_CLI_IGNORE_SIGINT"] = "1" });
        await process.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken);

        await SignalAsync(process.Id, "INT");
        await Task.Delay(1500, TestContext.Current.CancellationToken);

        try
        {
            Assert.False(process.HasExited);
            Assert.Contains(fake.ReadLog(), r => r.Event == "sigint");
        }
        finally
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task Unknown_persona_fails_clearly()
    {
        var psi = new ProcessStartInfo(fake.ExecutablePath("claude")) { ArgumentList = { "--fake-as", "gemini", "--version" } };
        var result = await RunAsync(psi);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("gemini", result.Err, StringComparison.Ordinal);
    }

    private sealed record Run(int ExitCode, string[] Out, string Err);

    private static string Normalize(string path) => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);

    private static string[] ReadRecording(string name) =>
        File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Recorded", name)).Where(l => l.Length > 0).ToArray();

    private Process StartFake(string cli, string[] args, Dictionary<string, string?>? env = null)
    {
        var psi = FakeStartInfo(cli, args, env);
        return Process.Start(psi)!;
    }

    private ProcessStartInfo FakeStartInfo(string cli, string[] args, Dictionary<string, string?>? env)
    {
        var psi = new ProcessStartInfo(fake.ExecutablePath(cli)) { WorkingDirectory = dirs.Project };
        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        // A null value removes the variable inherited from the test process.
        foreach (var (key, value) in env ?? [])
        {
            if (value is null)
            {
                psi.Environment.Remove(key);
            }
            else
            {
                psi.Environment[key] = value;
            }
        }

        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.RedirectStandardInput = true;
        foreach (var (key, value) in fake.Environment)
        {
            psi.Environment[key] = value;
        }

        return psi;
    }

    // ---------- 008: the Codex persona (`codex exec --json`, `codex exec resume <id>`, `codex login status`) ----------

    private const string CodexRecordedThread = "01a28915-2226-7612-a506-f1e03bd9ea70";

    [Fact]
    public async Task Codex_version_and_login_status_have_the_real_format()
    {
        var version = await RunFakeAsync("codex", ["--version"]);
        var login = await RunFakeAsync("codex", ["login", "status"]);
        var loggedOut = await RunFakeAsync("codex", ["login", "status"], new() { ["FAKE_CLI_AUTH_ERROR"] = "1" });

        Assert.Equal(["codex-cli 0.178.0"], version.Out);
        Assert.Equal(0, login.ExitCode);
        Assert.Equal(["Logged in using ChatGPT"], login.Out);
        Assert.Equal(1, loggedOut.ExitCode);
    }

    [Fact]
    public async Task Codex_first_turn_prints_the_recorded_events_with_a_thread_id_the_fake_chose()
    {
        var result = await RunFakeAsync("codex", ["exec", "--json", "do it"], new() { ["FAKE_CLI_THREAD_ID"] = NewSession });

        Assert.Equal(0, result.ExitCode);
        Assert.Equal($$"""{"type":"thread.started","thread_id":"{{NewSession}}"}""", result.Out[0]);
        Assert.Contains(result.Out, l => l.Contains("\"turn.completed\"", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Out, l => l.Contains(CodexRecordedThread, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Codex_resume_keeps_the_thread_id_it_was_given_and_prints_the_resume_recording()
    {
        var result = await RunFakeAsync("codex", ["exec", "resume", NewSession, "--json", "again"]);

        Assert.Equal($$"""{"type":"thread.started","thread_id":"{{NewSession}}"}""", result.Out[0]);
        Assert.Contains(result.Out, l => l.Contains("You asked me to run", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Codex_without_an_id_makes_a_new_one_each_time()
    {
        var first = await RunFakeAsync("codex", ["exec", "--json", "a"]);
        var second = await RunFakeAsync("codex", ["exec", "--json", "b"]);

        Assert.NotEqual(first.Out[0], second.Out[0]);
        Assert.DoesNotContain(CodexRecordedThread, first.Out[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Codex_auth_failure_is_the_real_message_on_stderr_with_exit_1()
    {
        var result = await RunFakeAsync("codex", ["exec", "--json", "x"], new() { ["FAKE_CLI_AUTH_ERROR"] = "1" });

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Out);
        Assert.Contains("Not logged in", result.Err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Codex_resume_without_exec_is_the_interactive_attach_and_prints_nothing()
    {
        var result = await RunFakeAsync("codex", ["resume", NewSession], new() { ["FAKE_CLI_EXIT"] = "7" });

        Assert.Equal(7, result.ExitCode);
        Assert.Empty(result.Out);
        Assert.Equal(["resume", NewSession], Assert.Single(fake.ReadLog(), r => r.Event == "start").Argv);
    }

    private Task<Run> RunFakeAsync(string cli, string[] args, Dictionary<string, string?>? env = null) =>
        RunAsync(FakeStartInfo(cli, args, env));

    private async Task<Run> RunAsync(ProcessStartInfo psi)
    {
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.RedirectStandardInput = true;
        foreach (var (key, value) in fake.Environment)
        {
            psi.Environment[key] = value;
        }

        using var process = Process.Start(psi)!;
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await process.WaitForExitAsync(timeout.Token);
        var lines = (await stdout).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToArray();
        return new Run(process.ExitCode, lines, await stderr);
    }

    private static async Task SignalAsync(int pid, string signal)
    {
        using var kill = Process.Start("kill", ["-" + signal, pid.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        await kill.WaitForExitAsync();
    }
}
