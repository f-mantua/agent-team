using System.Diagnostics;
using AgentTeam.Cli.Runner;
using AgentTeam.FakeCli;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>The real process host (T044), on real processes: the fake CLI of the tester.</summary>
public sealed class ProcessHostTests : IDisposable
{
    private readonly FakeCliPath fake = FakeCliPath.Create();
    private readonly TempDirs dirs = new();
    private readonly ProcessHost host = new() { InterruptGrace = TimeSpan.FromSeconds(2) };

    public void Dispose()
    {
        fake.Dispose();
        dirs.Dispose();
    }

    [Fact]
    public async Task A_turn_streams_stdout_and_stderr_lines_and_returns_the_exit_code()
    {
        var script = Script("""{"type":"system","subtype":"init","session_id":"{{SESSION_ID}}"}""",
            """{"fake":"stderr","text":"a warning"}""",
            """{"type":"result","subtype":"success"}""",
            """{"fake":"exit","code":3}""");
        var stdout = new List<string>();
        var stderr = new List<string>();

        var result = await host.RunAsync(Turn(new() { ["FAKE_CLI_SCRIPT"] = script, ["TEAM_AGENT"] = "be-dev" }),
            stdout.Add, stderr.Add, TestContext.Current.CancellationToken);

        Assert.Equal(new ProcessResult(3, Canceled: false), result);
        Assert.Equal(["""{"type":"system","subtype":"init","session_id":"s-1"}""", """{"type":"result","subtype":"success"}"""], stdout);
        Assert.Equal(["a warning"], stderr);
        var start = fake.ReadLog().First(r => r.Event == "start");
        Assert.Equal(["-p", "hello", "--session-id", "s-1"], start.Argv);
        Assert.Equal(dirs.Project, start.Cwd);
        Assert.Equal("be-dev", start.Env["TEAM_AGENT"]);
    }

    /// <summary>`codex exec` prints "Reading additional input from stdin" and waits for EOF: the host must close the pipe.</summary>
    [Fact]
    public async Task The_turn_gets_a_closed_stdin_so_a_cli_reading_it_does_not_wait()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "uses sh and cat");
        var invocation = new CliInvocation("/bin/sh", ["-c", "cat >/dev/null; echo eof-seen"], dirs.Project, new Dictionary<string, string>());
        var stdout = new List<string>();

        var result = await host.RunAsync(invocation, stdout.Add, _ => { }, TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);

        Assert.Equal(new ProcessResult(0, Canceled: false), result);
        Assert.Equal(["eof-seen"], stdout);
    }

    [Fact]
    public async Task Cancel_interrupts_the_turn_and_reports_it_canceled()
    {
        using var cts = new CancellationTokenSource();
        var firstLine = new TaskCompletionSource();
        var run = host.RunAsync(Turn(new() { ["FAKE_CLI_SLEEP_MS"] = "60000" }), _ => firstLine.TrySetResult(), _ => { }, cts.Token);
        await firstLine.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        var watch = Stopwatch.StartNew();

        cts.Cancel();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.True(result.Canceled);
        Assert.True(watch.Elapsed < host.InterruptGrace, $"took {watch.Elapsed}: the interrupt should end the turn before the grace period");
        if (!OperatingSystem.IsWindows())
        {
            Assert.Contains(fake.ReadLog(), r => r.Event == "sigint");
            Assert.Equal(130, result.ExitCode);
        }
    }

    [Fact]
    public async Task A_turn_that_ignores_the_interrupt_is_killed_with_its_whole_tree()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "uses sleep");
        var script = Script("""{"type":"system","subtype":"init"}""", """{"fake":"exec","argv":["sleep","300"],"wait":false}""",
            """{"fake":"stdout","text":"child started"}""", """{"fake":"sleep","ms":300000}""");
        using var cts = new CancellationTokenSource();
        var started = new TaskCompletionSource();
        var run = host.RunAsync(Turn(new() { ["FAKE_CLI_SCRIPT"] = script, ["FAKE_CLI_IGNORE_SIGINT"] = "1" }),
            line => { if (line == "child started") started.TrySetResult(); }, _ => { }, cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        var grandchild = fake.ReadLog().Single(r => r.Event == "exec").ExecPid!.Value;
        var fakePid = fake.ReadLog().First(r => r.Event == "start").Pid;

        cts.Cancel();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.True(result.Canceled);
        Assert.Contains(fake.ReadLog(), r => r.Event == "sigint");
        Assert.True(await GoneAsync(fakePid), "the CLI is still running");
        Assert.True(await GoneAsync(grandchild), "the child of the CLI is still running");
    }

    [Fact]
    public async Task A_finished_turn_does_not_wait_for_a_background_child_holding_the_output()
    {
        // An agent that starts something in the background (e.g. `team wait &`) must not keep the turn open.
        Assert.SkipWhen(OperatingSystem.IsWindows(), "uses sleep");
        var script = Script("""{"type":"result"}""", """{"fake":"exec","argv":["sleep","300"],"wait":false}""");
        var watch = Stopwatch.StartNew();

        var result = await host.RunAsync(Turn(new() { ["FAKE_CLI_SCRIPT"] = script }), _ => { }, _ => { }, TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(new ProcessResult(0, false), result);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15), $"took {watch.Elapsed}");
        KillQuietly(fake.ReadLog().Single(r => r.Event == "exec").ExecPid!.Value);
    }

    [Fact]
    public async Task Ending_a_group_seen_empty_sends_no_kill()
    {
        // T-14 review (pr-t14 1): once the group is seen empty its id may be reused; no signal may follow.
        var counts = new Queue<int>([2, 2, 0, 3]);
        var signals = new List<string>();
        var ending = new ProcessHost
        {
            TermGrace = TimeSpan.FromSeconds(5), GroupPoll = TimeSpan.FromMilliseconds(1),
            CountGroup = _ => counts.Count > 0 ? counts.Dequeue() : 3,
            SignalGroup = (signal, _) => { signals.Add(signal); return true; },
        };

        var left = await ending.EndGroupAsync(new CliProcess(4242, DateTimeOffset.UnixEpoch), TestContext.Current.CancellationToken);

        Assert.Equal(2, left);
        Assert.Equal(["TERM"], signals);
    }

    [Fact]
    public async Task A_group_still_alive_after_the_grace_is_killed_after_a_check_right_before()
    {
        var checks = 0;
        var signals = new List<string>();
        var ending = new ProcessHost
        {
            TermGrace = TimeSpan.FromMilliseconds(30), GroupPoll = TimeSpan.FromMilliseconds(5),
            CountGroup = _ => { checks++; return 1; },
            SignalGroup = (signal, _) => { signals.Add($"{signal}@{checks}"); return true; },
        };

        await ending.EndGroupAsync(new CliProcess(4242, DateTimeOffset.UnixEpoch), TestContext.Current.CancellationToken);

        Assert.Equal(2, signals.Count);
        Assert.Equal("TERM@2", signals[0]); // counted, then checked again right before the TERM
        Assert.StartsWith("KILL@", signals[1], StringComparison.Ordinal);
        Assert.Equal(checks, int.Parse(signals[1]["KILL@".Length..], System.Globalization.CultureInfo.InvariantCulture)); // the last check precedes the KILL
    }

    [Fact]
    public void The_group_poll_is_cheaper_where_ps_is_used()
    {
        Assert.Equal(OperatingSystem.IsLinux() ? TimeSpan.FromMilliseconds(50) : TimeSpan.FromMilliseconds(250), new ProcessHost().GroupPoll);
    }

    /// <summary>T-14 (review 11): what a turn left running in its group after it ended (a dev server started with &amp;).</summary>
    /// <summary>
    /// T-30: the test helper `Alive` checked File.Exists and then read /proc/&lt;pid&gt;/stat; a process reaped in between made
    /// the read throw IOException 'No such process'. Looking at a process while it ends must never throw.
    /// </summary>
    [Fact]
    public void Looking_at_a_process_that_ends_never_throws()
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "reads /proc");
        for (var i = 0; i < 300; i++)
        {
            using var process = Process.Start(new ProcessStartInfo("true") { UseShellExecute = false })!;
            while (!process.HasExited)
            {
                Alive(process.Id);
            }
            for (var after = 0; after < 300; after++)
            {
                Assert.False(Alive(process.Id) && after > 100, "a reaped process is not alive");
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task After_a_normal_turn_end_its_group_is_terminated_and_counted(bool ignoresTerm)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "process groups");
        var child = ignoresTerm ? """["sh","-c","trap '' TERM; sleep 300"]""" : """["sleep","300"]""";
        var script = Script("""{"type":"result"}""", $$"""{"fake":"exec","argv":{{child}},"wait":false}""");
        CliProcess? cli = null;
        var ending = new ProcessHost { InterruptGrace = TimeSpan.FromSeconds(2), TermGrace = TimeSpan.FromMilliseconds(500) };

        await ending.RunAsync(Turn(new() { ["FAKE_CLI_SCRIPT"] = script }), p => cli = p, _ => { }, _ => { }, TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        var left = fake.ReadLog().Single(r => r.Event == "exec").ExecPid!.Value;
        Assert.True(Alive(left), "the background child should outlive the turn");

        var killed = await ending.EndGroupAsync(cli!, TestContext.Current.CancellationToken);

        Assert.Equal(ignoresTerm ? 2 : 1, killed); // sh and its sleep, or the sleep
        Assert.True(await GoneAsync(left), "the background child is still running");
        Assert.Equal(0, await ending.EndGroupAsync(cli!, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_turn_reports_its_process_which_can_be_found_alive_and_killed_with_its_children()
    {
        // PR #14 item 4: what a new runner or attach does with the CLI of a runner that was killed.
        Assert.SkipWhen(OperatingSystem.IsWindows(), "uses sleep");
        var script = Script("""{"type":"system","subtype":"init"}""", """{"fake":"exec","argv":["sleep","300"],"wait":false}""",
            """{"fake":"stdout","text":"child started"}""", """{"fake":"sleep","ms":300000}""");
        var started = new TaskCompletionSource<CliProcess>();
        var output = new TaskCompletionSource();
        var run = host.RunAsync(Turn(new() { ["FAKE_CLI_SCRIPT"] = script, ["FAKE_CLI_IGNORE_SIGINT"] = "1" }), p => started.TrySetResult(p),
            line => { if (line == "child started") output.TrySetResult(); }, _ => { }, CancellationToken.None);
        var cli = await started.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        await output.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        var grandchild = fake.ReadLog().Single(r => r.Event == "exec").ExecPid!.Value;

        Assert.Equal(fake.ReadLog().First(r => r.Event == "start").Pid, cli.Id);
        Assert.True(host.IsAlive(cli));
        Assert.False(host.IsAlive(cli with { StartedAt = cli.StartedAt.AddMinutes(-5) }), "another process with a reused id is not ours");

        await host.KillAsync(cli, TestContext.Current.CancellationToken);
        await run.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Contains(fake.ReadLog(), r => r.Event == "sigint");
        Assert.True(await GoneAsync(grandchild), "the child of the CLI is still running");
        Assert.False(host.IsAlive(cli));
    }

    [Fact]
    public async Task Interactive_run_returns_the_exit_code()
    {
        var code = await host.RunInteractiveAsync(
            new CliInvocation(fake.ExecutablePath("claude"), ["--resume", "s-1"], dirs.Project, Env(new() { ["FAKE_CLI_EXIT"] = "4" })),
            TestContext.Current.CancellationToken);

        Assert.Equal(4, code);
        Assert.Equal(["--resume", "s-1"], fake.ReadLog().First(r => r.Event == "start").Argv);
    }

    [Fact]
    public async Task A_detached_process_runs_in_its_own_session_without_our_terminal()
    {
        var pid = host.StartDetached(Turn(new() { ["FAKE_CLI_SLEEP_MS"] = "60000" }));
        try
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
            while (!fake.ReadLog().Any(r => r.Event == "start") && DateTime.UtcNow < deadline)
            {
                await Task.Delay(50, TestContext.Current.CancellationToken);
            }

            var start = fake.ReadLog().First(r => r.Event == "start");
            Assert.Equal(pid, start.Pid);
            Assert.Equal(dirs.Project, start.Cwd);
            Assert.False(Process.GetProcessById(pid).HasExited);
            if (OperatingSystem.IsLinux())
            {
                Assert.NotEqual(SessionOf(Environment.ProcessId), SessionOf(pid));
                Assert.Equal("/dev/null", new FileInfo($"/proc/{pid}/fd/0").LinkTarget);
                Assert.Equal("/dev/null", new FileInfo($"/proc/{pid}/fd/1").LinkTarget);
            }
        }
        finally
        {
            KillQuietly(pid);
        }
    }

    [Fact]
    public void Locator_finds_an_executable_on_the_path()
    {
        var found = ExecutableLocator.Find("claude", fake.PathVariable);

        Assert.Equal(fake.ExecutablePath("claude"), found);
        Assert.Null(ExecutableLocator.Find("not-a-cli-anywhere", fake.PathVariable));
        Assert.Null(ExecutableLocator.Find("claude", null));
        Assert.Null(ExecutableLocator.Find("claude", ""));
    }

    [Fact]
    public void Locator_skips_files_that_are_not_executable_on_unix()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("unix permissions");
        }
        var first = dirs.NewDir("first");
        File.WriteAllText(Path.Combine(first, "claude"), "not executable");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(Path.Combine(first, "claude"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        Directory.CreateDirectory(Path.Combine(dirs.NewDir("second"), "claude"));

        var path = string.Join(Path.PathSeparator, first, Path.Combine(dirs.Root, "second"), fake.Directory);

        Assert.Equal(fake.ExecutablePath("claude"), ExecutableLocator.Find("claude", path));
    }

    [Fact]
    public void Locator_uses_PATHEXT_on_windows()
    {
        var bin = dirs.NewDir("bin");
        File.WriteAllText(Path.Combine(bin, "copilot.CMD"), "");
        File.WriteAllText(Path.Combine(bin, "claude"), "");

        Assert.Equal(Path.Combine(bin, "copilot.CMD"), ExecutableLocator.Find("copilot", bin, ".EXE;.CMD", windows: true));
        Assert.Null(ExecutableLocator.Find("claude", bin, ".EXE;.CMD", windows: true));
        Assert.Equal(Path.Combine(bin, "copilot.CMD"), ExecutableLocator.Find("copilot", bin, null, windows: true));
    }

    [Theory]
    [InlineData("claude", "2.1.341 (Claude Code)")]
    [InlineData("copilot", "GitHub Copilot CLI 1.0.117.")]
    public async Task Locator_reads_the_version_output(string cli, string expected)
    {
        var output = await ExecutableLocator.ReadVersionAsync(fake.ExecutablePath(cli), fake.Environment, TimeSpan.FromSeconds(30),
            TestContext.Current.CancellationToken);

        Assert.Equal(expected, output);
    }

    [Fact]
    public async Task Locator_gives_null_for_a_version_that_cannot_be_read()
    {
        var output = await ExecutableLocator.ReadVersionAsync(Path.Combine(dirs.Root, "missing"), new Dictionary<string, string>(),
            TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Null(output);
    }

    [Fact]
    public async Task Without_setsid_nor_perl_no_turn_and_no_attach_start()
    {
        // PR #14 second review (item 3): without a process group of its own, an orphan could not be stopped.
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix process groups");
            return;
        }
        var noSetsid = new Dictionary<string, string> { ["PATH"] = fake.Directory };
        var turn = Turn(noSetsid) with { Environment = new Dictionary<string, string>(Env(new()), StringComparer.Ordinal) { ["PATH"] = fake.Directory } };

        var headless = await Assert.ThrowsAsync<CliException>(() => host.RunAsync(turn, _ => { }, _ => { }, TestContext.Current.CancellationToken));
        var interactive = await Assert.ThrowsAsync<CliException>(() => host.RunInteractiveAsync(turn, TestContext.Current.CancellationToken));

        Assert.All([headless, interactive], ex =>
        {
            Assert.Equal(Contracts.ErrorCodes.ValidationError, ex.Code);
            Assert.StartsWith("no process isolation: neither setsid nor perl", ex.Message, StringComparison.Ordinal);
        });
        Assert.False(File.Exists(fake.LogFile) && File.ReadAllText(fake.LogFile).Length > 0, "the CLI must not run");
    }

    [Fact]
    public void The_isolated_command_line_keeps_the_cli_and_its_arguments_as_separate_argv()
    {
        // Architect (T-12 a): never interpolated into a shell or Perl source.
        string[] args = ["-p", "x'; rm -rf / #", "$(id)", "--", "@ARGV"];

        Assert.Equal(["/usr/bin/setsid", "/bin/claude", .. args],
            ProcessHost.IsolatedArgv(new ProcessIsolation("setsid", "/usr/bin/setsid"), "/bin/claude", args));
        Assert.Equal(["/usr/bin/perl", "-MPOSIX", "-e", ProcessHost.PerlNewSession, "--", "/bin/claude", .. args],
            ProcessHost.IsolatedArgv(new ProcessIsolation("perl", "/usr/bin/perl"), "/bin/claude", args));
        Assert.DoesNotContain("'", ProcessHost.PerlNewSession, StringComparison.Ordinal);
    }

    [Fact]
    public void Isolation_prefers_setsid_then_perl()
    {
        var both = dirs.NewDir("both");
        var perlOnly = dirs.NewDir("perl-only");
        foreach (var (dir, tool) in new[] { (both, "setsid"), (both, "perl"), (perlOnly, "perl") })
        {
            var file = Path.Combine(dir, tool);
            File.WriteAllText(file, "");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        Assert.Equal(new ProcessIsolation("setsid", Path.Combine(both, "setsid")), ProcessHost.FindIsolation(both));
        Assert.Equal(new ProcessIsolation("perl", Path.Combine(perlOnly, "perl")), ProcessHost.FindIsolation(perlOnly));
        Assert.Null(ProcessHost.FindIsolation(fake.Directory));
    }

    [Fact]
    public async Task Without_setsid_the_turn_runs_under_perl_in_its_own_group_and_is_interrupted_as_one()
    {
        // Architect (T-12 a): macOS has perl but no setsid. Forced here with a PATH holding only perl and the fake CLI.
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix process groups");
        var perl = ExecutableLocator.Find("perl", Environment.GetEnvironmentVariable("PATH"));
        Assert.SkipWhen(perl is null, "perl is not installed");
        var perlDir = dirs.NewDir("perl-bin");
        File.CreateSymbolicLink(Path.Combine(perlDir, "perl"), perl!);
        var turn = Turn(new() { ["FAKE_CLI_SLEEP_MS"] = "60000" });
        turn = turn with
        {
            Environment = new Dictionary<string, string>(turn.Environment, StringComparer.Ordinal) { ["PATH"] = perlDir + Path.PathSeparator + fake.Directory },
        };
        using var cts = new CancellationTokenSource();
        var firstLine = new TaskCompletionSource();
        CliProcess? started = null;

        var run = host.RunAsync(turn, p => started = p, _ => firstLine.TrySetResult(), _ => { }, cts.Token);
        await firstLine.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        // /proc/<pid>/stat: "pid (comm) state ppid pgrp session ..."
        var stat = File.ReadAllText($"/proc/{started!.Id}/stat");
        var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
        Assert.Equal(started.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), fields[2]);
        Assert.Equal(started.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), fields[3]);
        await cts.CancelAsync();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.True(result.Canceled);
        Assert.Contains(fake.ReadLog(), r => r.Event == "sigint");
    }

    [Fact]
    public async Task Under_perl_the_arguments_reach_the_cli_as_given_never_interpolated()
    {
        // QA (T-12 a): the perl wrapper must not read the CLI's arguments as perl: '$x', '@ARGV', backticks, ';',
        // a line break and quotes reach the CLI byte for byte.
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix process groups");
        var perl = ExecutableLocator.Find("perl", Environment.GetEnvironmentVariable("PATH"));
        Assert.SkipWhen(perl is null, "perl is not installed");
        var perlDir = dirs.NewDir("perl-bin");
        File.CreateSymbolicLink(Path.Combine(perlDir, "perl"), perl!);
        var marker = Path.Combine(dirs.Root, "pwned");
        string[] args =
        [
            "-p", "$ARGV[0] @ARGV $0 %ENV ${\\`touch " + marker + "`}", "`touch " + marker + "`", "a; touch " + marker,
            "line1\nline2", "--", "-e", "  two  spaces  ", "\"quoted\" 'single'", "",
        ];
        var turn = new CliInvocation(fake.ExecutablePath("claude"), args, dirs.Project, Env([]));
        turn = turn with
        {
            Environment = new Dictionary<string, string>(turn.Environment, StringComparer.Ordinal) { ["PATH"] = perlDir + Path.PathSeparator + fake.Directory },
        };

        var result = await host.RunAsync(turn, _ => { }, _ => { }, _ => { }, TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.False(result.Canceled);
        var start = Assert.Single(fake.ReadLog(), r => r.Event == "start");
        Assert.Equal(args, start.Argv);
        Assert.False(File.Exists(marker));
    }

    private CliInvocation Turn(Dictionary<string, string> variables) =>
        new(fake.ExecutablePath("claude"), ["-p", "hello", "--session-id", "s-1"], dirs.Project, Env(variables));

    private Dictionary<string, string> Env(Dictionary<string, string> variables)
    {
        foreach (var (key, value) in fake.Environment)
        {
            variables.TryAdd(key, value);
        }
        return variables;
    }

    private string Script(params string[] lines)
    {
        var path = Path.Combine(dirs.Root, $"script-{Guid.NewGuid():N}.jsonl");
        File.WriteAllLines(path, lines);
        return path;
    }

    private static async Task<bool> GoneAsync(int pid)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if (!Alive(pid))
            {
                return true;
            }
            await Task.Delay(50);
        }
        return false;
    }

    private static bool Alive(int pid)
    {
        if (OperatingSystem.IsLinux())
        {
            // A zombie (exited, not yet reaped by its new parent) counts as gone.
            try
            {
                return File.ReadAllText($"/proc/{pid}/stat").Split(')')[1].Trim()[0] != 'Z';
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Gone (also between opening and reading: ESRCH 'No such process', T-30).
                return false;
            }
        }
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static string SessionOf(int pid) => File.ReadAllText($"/proc/{pid}/stat").Split(')')[1].Trim().Split(' ')[3];

    private static void KillQuietly(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
    }
}
