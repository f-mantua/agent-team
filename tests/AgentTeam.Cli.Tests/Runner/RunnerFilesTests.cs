using System.Text.Json.Nodes;
using AgentTeam.Cli.Runner;

namespace AgentTeam.Cli.Tests.Runner;

public class RunnerFilesTests
{
    private const string ProjectId = "01M98EF09BVNVH3W61E2EAB0RK";

    private static readonly DateTimeOffset T0 = new(2026, 12, 11, 20, 0, 0, TimeSpan.Zero);

    [Fact]
    public void The_folder_is_runners_project_agent_in_the_data_directory()
    {
        using var dirs = new TempDirs();

        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");

        var folder = Path.Combine(dirs.DataDir, "runners", ProjectId, "be-dev");
        Assert.Equal(folder, files.Directory);
        Assert.Equal(Path.Combine(folder, "runner.lock"), files.RunnerLockPath);
        Assert.Equal(Path.Combine(folder, "session.lock"), files.SessionLockPath);
        Assert.Equal(Path.Combine(folder, "state.json"), files.StatePath);
        Assert.Equal(Path.Combine(folder, "stop"), files.StopPath);
        Assert.Equal(Path.Combine(folder, "permission.json"), files.PermissionPath);
        Assert.Equal(Path.Combine(folder, "log.jsonl"), files.LogPath);
        Assert.Equal(Path.Combine(folder, "log.1.jsonl"), files.RotatedLogPath);
        Assert.Equal(Path.Combine(folder, "agent.json"), files.AgentPath);
        Assert.False(Directory.Exists(folder));
    }

    [Theory]
    [InlineData(ProjectId, "../evil")]
    [InlineData(ProjectId, "Be Dev")]
    [InlineData(ProjectId, "")]
    [InlineData("../01M98", "be-dev")]
    [InlineData("01M98/x", "be-dev")]
    [InlineData("", "be-dev")]
    [InlineData(ProjectId + "\n", "be-dev")]
    public void Project_and_agent_cannot_leave_the_runners_folder(string projectId, string agent)
    {
        using var dirs = new TempDirs();

        Assert.Throws<ArgumentException>(() => RunnerFiles.For(dirs.DataDir, projectId, agent));
    }

    [Fact]
    public void State_round_trips_through_an_atomic_write_in_the_contract_format()
    {
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");
        Assert.Null(files.ReadState());
        var state = new RunnerState
        {
            Agent = "be-dev",
            ProjectId = ProjectId,
            Cli = "claude",
            CliVersion = "2.1.341",
            Pid = 12345,
            State = RunnerStatus.Waiting,
            Since = T0,
            SessionId = "e5161762-c951-44d1-a6a0-c9a71229f0f2",
            SessionCreated = true,
            LastTurn = new LastTurn
            {
                StartedAt = T0.AddMinutes(-2), EndedAt = T0.AddMinutes(-1), ExitCode = 0, Outcome = TurnOutcome.AuthFailed, CostUsd = 0.08m,
            },
            TurnStarts = [T0.AddMinutes(-2)],
            ConsecutiveFailures = 1,
        };

        files.WriteState(state);
        files.WriteState(state with { State = RunnerStatus.Running, TurnInProgress = true });

        var read = files.ReadState()!;
        Assert.Equal(RunnerStatus.Running, read.State);
        Assert.True(read.TurnInProgress);
        Assert.Equal(state.LastTurn, read.LastTurn);
        Assert.Equal(state.TurnStarts, read.TurnStarts);
        Assert.Equal(state.PendingMessages, read.PendingMessages);
        Assert.Equal(state with { State = RunnerStatus.Running, TurnInProgress = true, TurnStarts = read.TurnStarts, PendingMessages = read.PendingMessages }, read);
        Assert.Equal(["state.json"], Directory.GetFiles(files.Directory).Select(Path.GetFileName));

        var json = JsonNode.Parse(File.ReadAllText(files.StatePath))!;
        Assert.Equal("be-dev", (string?)json["agent"]);
        Assert.Equal(ProjectId, (string?)json["projectId"]);
        Assert.Equal("running", (string?)json["state"]);
        Assert.Equal("e5161762-c951-44d1-a6a0-c9a71229f0f2", (string?)json["sessionId"]);
        Assert.True((bool)json["sessionCreated"]!);
        Assert.Equal("auth_failed", (string?)json["lastTurn"]!["outcome"]);
        Assert.Equal(0.08m, (decimal)json["lastTurn"]!["costUsd"]!);
        Assert.Equal(1, (int)json["consecutiveFailures"]!);
        Assert.True(json.AsObject().ContainsKey("lastError"));
        Assert.Equal(T0, DateTimeOffset.Parse((string)json["since"]!));
    }

    [Fact]
    public void Every_state_and_outcome_has_its_contract_name()
    {
        // permission and attached are display-only (DisplayState), never written to state.json (T-17 review).
        Assert.Equal(["starting", "waiting", "running", "paused", "stopped", "failed"],
            Enum.GetValues<RunnerStatus>().Select(s => Name(s)));
        Assert.Equal(["ok", "failed", "auth_failed", "timeout", "interrupted"], Enum.GetValues<TurnOutcome>().Select(o => Name(o)));

        static string Name<T>(T value) => (string)JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(value, RunnerFiles.JsonOptions))!;
    }

    [Fact]
    public void Runner_lock_has_one_holder_at_a_time_and_is_free_after_dispose()
    {
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");
        var other = RunnerFiles.For(dirs.DataDir, ProjectId, "fe-dev");

        using (var first = files.TryLockRunner())
        {
            Assert.NotNull(first);
            Assert.Null(files.TryLockRunner());
            using var otherAgent = other.TryLockRunner();
            Assert.NotNull(otherAgent);
            Assert.True(files.IsRunnerLocked());
        }

        Assert.False(files.IsRunnerLocked());
        using var again = files.TryLockRunner();
        Assert.NotNull(again);
    }

    [Fact]
    public void Permits_journal_marks_an_expired_question_and_closes_only_its_own()
    {
        // T-14 (review 12): a late notice must not delete the file of a newer question.
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");
        var journal = new AgentTeam.Cli.Runner.Permit.RunnerJournal(files);
        journal.QuestionPending(new AgentTeam.Cli.Runner.Permit.PendingQuestion("01Q1", "Bash", T0));

        journal.QuestionExpired("01Q1");
        var expired = files.ReadPermission()!;
        Assert.Null(expired.QuestionId);
        Assert.Equal(["01Q1"], expired.Expired!);

        // pr-t14 review 2: a new question never drops an expired one whose notice is not sent yet.
        journal.QuestionPending(new AgentTeam.Cli.Runner.Permit.PendingQuestion("01Q2", "Bash", T0));
        var both = files.ReadPermission()!;
        Assert.Equal("01Q2", both.QuestionId);
        Assert.Equal(["01Q1"], both.Expired!);

        journal.QuestionClosed("01Q1"); // Q1's notice sent
        var onlyQ2 = files.ReadPermission()!;
        Assert.Equal("01Q2", onlyQ2.QuestionId);
        Assert.Empty(onlyQ2.Expired ?? []);

        journal.QuestionExpired("01Q2");
        journal.QuestionClosed("01Q2");
        Assert.Null(files.ReadPermission());
    }

    /// <summary>What a status probe (team runners, stop, attach) holds for a moment: a shared lock on the file.</summary>
    static FileStream ProbeLike(string path) => new(path, FileMode.OpenOrCreate, FileAccess.Read, FileShare.ReadWrite);

    [Fact]
    public void A_probe_in_progress_does_not_make_taking_the_lock_fail()
    {
        // T-14 (review 10): team up printed "started" while the spawned runner lost its lock to a team runners probe.
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");
        files.EnsureDirectory();

        foreach (var (path, take) in new (string, Func<FileLock?>)[] { (files.RunnerLockPath, files.TryLockRunner), (files.SessionLockPath, files.TryLockSession) })
        {
            var probe = ProbeLike(path);
            // A dedicated thread, not the thread pool: under a busy CI pool a timer continuation can start after the
            // 200 ms grace, while TryLock blocks this thread (a real probe runs in another process).
            var release = new Thread(() => { Thread.Sleep(50); probe.Dispose(); }) { IsBackground = true };
            release.Start();

            using var taken = take();
            release.Join();

            Assert.NotNull(taken);
        }
    }

    [Fact]
    public void Probes_do_not_see_each_other_as_a_holder()
    {
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");
        files.EnsureDirectory();
        File.WriteAllText(files.RunnerLockPath, "");
        File.WriteAllText(files.SessionLockPath, "");

        using (ProbeLike(files.RunnerLockPath))
        using (ProbeLike(files.SessionLockPath))
        {
            Assert.False(files.IsRunnerLocked());
            Assert.False(files.IsSessionLocked());
        }
    }

    [Fact]
    public void Session_lock_is_independent_from_the_runner_lock()
    {
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");

        using var runner = files.TryLockRunner();
        using var session = files.TryLockSession();

        Assert.NotNull(runner);
        Assert.NotNull(session);
        Assert.Null(files.TryLockSession());
        Assert.True(files.IsSessionLocked());
    }

    [Fact]
    public async Task Waiting_for_the_session_lock_returns_once_the_holder_releases_it()
    {
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");
        var held = files.TryLockSession()!;

        var waiting = files.WaitSessionLockAsync(TimeSpan.FromMilliseconds(10), TimeProvider.System, TestContext.Current.CancellationToken);
        await Task.Delay(150, TestContext.Current.CancellationToken);
        Assert.False(waiting.IsCompleted);

        held.Dispose();
        using var acquired = await waiting.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.True(files.IsSessionLocked());
    }

    [Fact]
    public async Task Waiting_for_the_session_lock_can_be_canceled()
    {
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");
        using var held = files.TryLockSession()!;
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => files.WaitSessionLockAsync(TimeSpan.FromMilliseconds(10), TimeProvider.System, cts.Token));
    }

    [Fact]
    public void Stop_request_is_written_read_and_cleared()
    {
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");
        Assert.Null(files.ReadStop());

        files.RequestStop(new StopRequest(Now: true, At: T0));

        Assert.Equal(new StopRequest(true, T0), files.ReadStop());
        var json = JsonNode.Parse(File.ReadAllText(files.StopPath))!;
        Assert.True((bool)json["now"]!);
        Assert.Equal(T0, DateTimeOffset.Parse((string)json["at"]!));

        files.ClearStop();
        files.ClearStop();
        Assert.Null(files.ReadStop());
    }

    [Fact]
    public void Agent_file_holds_project_server_and_spec()
    {
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");
        Assert.Null(files.ReadAgent());
        var spec = new AgentSpec
        {
            Name = "be-dev", Role = "dev", Cli = "claude", Workdir = dirs.Project, Model = "opus",
            Permissions = PermissionProfile.ReadOnly, Allow = ["Bash(dotnet test:*)"], Deny = ["Bash(rm:*)"],
            MaxTurnsPerHour = 7, PermissionTimeoutMinutes = 3, TurnTimeoutMinutes = 9,
            Delegation = new DelegationSettings
            {
                Lead = true, LeadTimeoutMinutes = 7, UndoSeconds = 45, Commands = ["dotnet build"], Escalate = ["push", "deploy"],
                Categories = new Dictionary<string, IReadOnlyList<string>> { ["deploy"] = ["./scripts/deploy.sh"] },
            },
        };

        files.WriteAgent(new RunnerAgent(ProjectId, "http://127.0.0.1:5199", spec));

        var read = files.ReadAgent()!;
        Assert.Equal(ProjectId, read.ProjectId);
        Assert.Equal("http://127.0.0.1:5199", read.ServerUrl);
        // Records compare their lists by reference: the lists are compared one by one.
        Assert.Equal(spec with { Allow = read.Agent.Allow, Deny = read.Agent.Deny, Delegation = read.Agent.Delegation }, read.Agent);
        Assert.Equivalent(spec.Delegation, read.Agent.Delegation, strict: true);
        Assert.Equal(spec.Allow, read.Agent.Allow);
        Assert.Equal(spec.Deny, read.Agent.Deny);
        var json = JsonNode.Parse(File.ReadAllText(files.AgentPath))!;
        Assert.Equal("readonly", (string?)json["agent"]!["permissions"]);
        Assert.Equal("http://127.0.0.1:5199", (string?)json["serverUrl"]);
    }

    [Fact]
    public void Permission_file_is_written_read_and_cleared()
    {
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");
        Assert.Null(files.ReadPermission());

        files.WritePermission(new PendingPermission("01QID", "Bash", T0));

        Assert.Equal(new PendingPermission("01QID", "Bash", T0), files.ReadPermission());
        Assert.Equal("01QID", (string?)JsonNode.Parse(File.ReadAllText(files.PermissionPath))!["questionId"]);
        files.ClearPermission();
        Assert.Null(files.ReadPermission());
    }

    [Fact]
    public void Log_lines_are_json_objects_with_a_utc_timestamp()
    {
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev", new FixedTime(T0));

        files.LogEvent("turn_start", new JsonObject { ["turn"] = 7, ["messages"] = new JsonArray("01K") });
        files.LogCli(7, "{\"type\":\"result\"}", stderr: false);
        files.LogCli(7, "warning\nsecond", stderr: true);
        files.AppendLog(new JsonObject { ["ts"] = "x", ["kind"] = "runner", ["event"] = "stopped" });

        var lines = File.ReadAllLines(files.LogPath);
        Assert.Equal(4, lines.Length);
        var start = JsonNode.Parse(lines[0])!.AsObject();
        Assert.Equal(["ts", "kind", "event", "turn", "messages"], start.Select(p => p.Key));
        Assert.Equal("2026-12-11T20:00:00.0000000Z", (string?)start["ts"]);
        Assert.Equal("runner", (string?)start["kind"]);
        Assert.Equal("turn_start", (string?)start["event"]);
        var cli = JsonNode.Parse(lines[1])!;
        Assert.Equal("cli", (string?)cli["kind"]);
        Assert.Equal(7, (int)cli["turn"]!);
        Assert.Equal("{\"type\":\"result\"}", (string?)cli["line"]);
        var err = JsonNode.Parse(lines[2])!;
        Assert.Equal("cli_err", (string?)err["kind"]);
        Assert.Equal("warning\nsecond", (string?)err["line"]);
        Assert.Equal("stopped", (string?)JsonNode.Parse(lines[3])!["event"]);
    }

    [Fact]
    public void Log_rotates_to_log_1_at_the_size_limit_keeping_one_old_file()
    {
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev", new FixedTime(T0)) with { LogLimitBytes = 400 };

        for (var i = 0; i < 20; i++)
        {
            files.LogCli(1, $"line {i:D2} " + new string('x', 40), stderr: false);
        }

        Assert.True(new FileInfo(files.LogPath).Length <= 400);
        Assert.True(new FileInfo(files.RotatedLogPath).Length <= 400);
        Assert.Equal([files.RotatedLogPath, files.LogPath], files.LogFiles());
        var all = files.LogFiles().SelectMany(File.ReadAllLines).Select(l => (string)JsonNode.Parse(l)!["line"]!).ToList();
        Assert.Equal("line 19 " + new string('x', 40), all[^1]);
        Assert.Equal(Enumerable.Range(20 - all.Count, all.Count).Select(i => $"line {i:D2} " + new string('x', 40)), all);
        Assert.Equal(["log.1.jsonl", "log.jsonl", "log.lock"], Directory.GetFiles(files.Directory).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void Log_can_be_appended_while_another_process_has_it_open_for_writing()
    {
        // The runner and `team permit` (event `permission`) both append to log.jsonl.
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");
        files.LogEvent("started");
        using var other = new FileStream(files.LogPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);

        files.LogEvent("permission");

        Assert.Equal(2, File.ReadAllLines(files.LogPath).Length);
    }

    [Fact]
    public async Task Writers_at_the_same_time_never_tear_lines_or_pass_the_limit()
    {
        // PR #14 item 11: stdout, stderr, attach and permit append and rotate at once; each writer has its own
        // RunnerFiles (as separate processes do), so only the cross-process log lock orders them.
        using var dirs = new TempDirs();
        const long Limit = 2000;
        var writers = Enumerable.Range(0, 8).Select(_ => RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev") with { LogLimitBytes = Limit }).ToList();
        var largest = 0L;

        await Task.WhenAll(writers.Select((w, n) => Task.Run(() =>
        {
            for (var i = 0; i < 150; i++)
            {
                w.LogCli(n, $"writer {n} line {i:D3} " + new string('x', 30), stderr: false);
                var size = new FileInfo(w.LogPath) is { Exists: true } info ? info.Length : 0;
                InterlockedMax(ref largest, size);
            }
        }, TestContext.Current.CancellationToken)));

        Assert.True(largest <= Limit, $"log.jsonl reached {largest} bytes, over the {Limit} limit");
        foreach (var file in writers[0].LogFiles())
        {
            Assert.True(new FileInfo(file).Length <= Limit);
            Assert.All(File.ReadAllLines(file), l => Assert.NotNull(JsonNode.Parse(l)!["line"]));
        }
    }

    static void InterlockedMax(ref long target, long value)
    {
        long seen;
        while ((seen = Interlocked.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen)
        {
        }
    }

    [Fact]
    public void Log_files_lists_only_existing_files_oldest_first()
    {
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");

        Assert.Empty(files.LogFiles());
        files.LogEvent("started");
        Assert.Equal([files.LogPath], files.LogFiles());
    }

    [Fact]
    public void Runners_of_a_project_are_listed_by_agent_name()
    {
        using var dirs = new TempDirs();
        RunnerFiles.For(dirs.DataDir, ProjectId, "tester").EnsureDirectory();
        RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev").EnsureDirectory();
        RunnerFiles.For(dirs.DataDir, "01OTHER", "fe-dev").EnsureDirectory();
        Directory.CreateDirectory(Path.Combine(dirs.DataDir, "runners", ProjectId, "Not An Agent"));

        Assert.Equal(["be-dev", "tester"], RunnerFiles.ForProject(dirs.DataDir, ProjectId).Select(r => r.Agent));
        Assert.Empty(RunnerFiles.ForProject(dirs.DataDir, "01NONE"));
    }

    [Fact]
    public void A_runner_folder_from_its_path_is_the_one_the_runner_uses()
    {
        // `team permit` gets the folder from AGENT_TEAM_RUNNER_DIR.
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");
        files.RequestStop(new StopRequest(false, T0));

        var fromPath = RunnerFiles.At(files.Directory);

        Assert.Equal(files.Directory, fromPath.Directory);
        Assert.Equal("be-dev", fromPath.Agent);
        Assert.Equal(new StopRequest(false, T0), fromPath.ReadStop());
    }

    [Fact]
    public void Folder_is_700_and_every_file_600_on_unix()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev") with { LogLimitBytes = 100 };

        files.WriteState(new RunnerState
        {
            Agent = "be-dev", ProjectId = ProjectId, Cli = "claude", Pid = 1, State = RunnerStatus.Starting, Since = T0, SessionId = "s",
        });
        using (files.TryLockRunner())
        using (files.TryLockSession())
        {
        }
        files.RequestStop(new StopRequest(false, T0));
        files.WriteAgent(new RunnerAgent(ProjectId, "http://127.0.0.1:5199",
            new AgentSpec { Name = "be-dev", Role = "dev", Cli = "claude", Workdir = dirs.Project }));
        files.WritePermission(new PendingPermission("q", "Bash", T0));
        for (var i = 0; i < 5; i++)
        {
            files.LogEvent("waiting");
        }

        const UnixFileMode Folder = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        foreach (var dir in new[] { files.Directory, Path.GetDirectoryName(files.Directory)!, Path.Combine(dirs.DataDir, "runners") })
        {
            Assert.Equal(Folder, File.GetUnixFileMode(dir));
        }
        var all = Directory.GetFiles(files.Directory);
        Assert.Equal(9, all.Length); // log.lock included (PR #14 item 11)
        foreach (var file in all)
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
        }
    }

    [Fact]
    public void Try_read_permission_is_null_when_the_file_is_missing_or_unreadable()
    {
        // T-17 step 3 (maint 2/7 c): the runner and permit treat an unreadable permission.json as no question.
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");
        Assert.Null(files.TryReadPermission());

        files.WritePermission(new PendingPermission("01Q", "Bash", T0));
        Assert.Equal("01Q", files.TryReadPermission()!.QuestionId);

        File.WriteAllText(files.PermissionPath, "{ not json");
        Assert.Null(files.TryReadPermission());
        Assert.Throws<RunnerException>(files.ReadPermission);
    }

    [Fact]
    public void A_corrupted_state_file_is_a_validation_error_naming_the_file()
    {
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");
        files.EnsureDirectory();
        File.WriteAllText(files.StatePath, "{ not json");

        // T-17: AgentTeam.Runner throws its own exception; the CLI prints it as a CliException (same code and exit).
        var ex = Assert.Throws<RunnerException>(files.ReadState);

        Assert.Equal(AgentTeam.Contracts.ErrorCodes.ValidationError, ex.Code);
        Assert.Contains(files.StatePath, ex.Message);
    }

    [Fact]
    public void An_unreadable_runner_file_is_a_validation_error_naming_the_file()
    {
        // Tester (T-17): access and I/O errors are RunnerException too, not only bad JSON (here: a directory).
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");
        Directory.CreateDirectory(files.StatePath);
        Directory.CreateDirectory(files.PermissionPath);

        var ex = Assert.Throws<RunnerException>(files.ReadState);

        Assert.Equal(AgentTeam.Contracts.ErrorCodes.ValidationError, ex.Code);
        Assert.Contains("Unreadable runner file", ex.Message, StringComparison.Ordinal);
        Assert.Contains(files.StatePath, ex.Message, StringComparison.Ordinal);
        Assert.Null(files.TryReadPermission());
    }

    [Fact]
    public void A_lock_path_that_cannot_be_opened_is_a_validation_error_naming_it()
    {
        // Architect (T-17): probing or taking a lock whose path is a directory is a broken runner folder, not "locked".
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");
        Directory.CreateDirectory(files.RunnerLockPath);

        var probe = Assert.Throws<RunnerException>(() => files.IsRunnerLocked());
        var take = Assert.Throws<RunnerException>(() => files.TryLockRunner());

        Assert.Contains(files.RunnerLockPath, probe.Message, StringComparison.Ordinal);
        Assert.Contains(files.RunnerLockPath, take.Message, StringComparison.Ordinal);
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
