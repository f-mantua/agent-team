using AgentTeam.Cli.Runner;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>T-17 step 1: the state `team runners` shows, read from the runner files (was RunnerCommands.Describe).</summary>
public class RunnerStatusReaderTests
{
    private const string ProjectId = "01M98EF09BVNVH3W61E2EAB0RK";

    private static readonly DateTimeOffset T0 = new(2026, 12, 11, 20, 0, 0, TimeSpan.Zero);

    private static RunnerState State(RunnerStatus status) => new()
    {
        Agent = "be-dev",
        ProjectId = ProjectId,
        Cli = "claude",
        Pid = 1,
        State = status,
        Since = T0,
        SessionId = "0123456789abcdef",
    };

    [Fact]
    public void No_state_file_is_stopped()
    {
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");

        var view = RunnerStatusReader.Read(files);

        Assert.Null(view.State);
        Assert.Equal(DisplayState.Stopped, view.Display);
        Assert.Equal("stopped", view.StateName);
        Assert.Equal("stopped", view.Label);
        Assert.Null(view.PermissionQuestionId);
    }

    [Theory]
    [InlineData(RunnerStatus.Starting)]
    [InlineData(RunnerStatus.Waiting)]
    [InlineData(RunnerStatus.Running)]
    [InlineData(RunnerStatus.Paused)]
    public void A_live_state_without_the_runner_lock_is_runner_gone(RunnerStatus status)
    {
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");
        files.WriteState(State(status));

        var view = RunnerStatusReader.Read(files);

        Assert.Equal(DisplayState.RunnerGone, view.Display);
        Assert.Equal("stopped", view.StateName);
        Assert.Equal("stopped (runner gone)", view.Label);
        Assert.NotNull(view.State);
    }

    [Theory]
    [InlineData(RunnerStatus.Stopped, DisplayState.Stopped, "stopped")]
    [InlineData(RunnerStatus.Failed, DisplayState.Failed, "failed")]
    public void A_final_state_without_the_runner_lock_is_shown_as_it_is(RunnerStatus status, DisplayState display, string name)
    {
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");
        files.WriteState(State(status));

        var view = RunnerStatusReader.Read(files);

        Assert.Equal(display, view.Display);
        Assert.Equal(name, view.StateName);
        Assert.Equal(name, view.Label);
    }

    [Theory]
    [InlineData(RunnerStatus.Starting, DisplayState.Starting, "starting")]
    [InlineData(RunnerStatus.Waiting, DisplayState.Waiting, "waiting")]
    [InlineData(RunnerStatus.Running, DisplayState.Running, "running")]
    [InlineData(RunnerStatus.Paused, DisplayState.Paused, "paused")]
    public void A_live_runner_shows_its_state(RunnerStatus status, DisplayState display, string name)
    {
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");
        files.WriteState(State(status));
        using var runner = files.TryLockRunner();

        var view = RunnerStatusReader.Read(files);

        Assert.Equal(display, view.Display);
        Assert.Equal(name, view.StateName);
        Assert.Equal(name, view.Label);
    }

    [Fact]
    public void A_live_runner_waiting_on_a_permission_question_shows_it()
    {
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");
        files.WriteState(State(RunnerStatus.Running));
        files.WritePermission(new PendingPermission("01Q", "Bash", T0));
        using var runner = files.TryLockRunner();

        var view = RunnerStatusReader.Read(files);

        Assert.Equal(DisplayState.Permission, view.Display);
        Assert.Equal("permission", view.StateName);
        Assert.Equal("01Q", view.PermissionQuestionId);
    }

    [Theory]
    [InlineData("lead", "permission (lead)")]
    [InlineData("undo", "permission (undo)")]
    [InlineData("human", "permission (human)")]
    [InlineData("fine\u001b[2J", "permission")] // the agent can write the file: only the known words are shown
    [InlineData(null, "permission")]
    public void A_delegated_request_shows_who_it_waits_for(string? phase, string label)
    {
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");
        files.WriteState(State(RunnerStatus.Running));
        files.WritePermission(new PendingPermission(null, "Bash", T0, PermissionId: "01P", Phase: phase));
        using var runner = files.TryLockRunner();

        var view = RunnerStatusReader.Read(files);

        Assert.Equal((DisplayState.Permission, "permission", label), (view.Display, view.StateName, view.Label));
        Assert.Null(view.PermissionQuestionId);
    }

    [Fact]
    public void Only_expired_questions_or_a_dead_runner_are_not_a_permission_wait()
    {
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");
        files.WriteState(State(RunnerStatus.Running));
        files.WritePermission(new PendingPermission(null, null, null, ["01OLD"]));
        using (files.TryLockRunner())
        {
            Assert.Equal(DisplayState.Running, RunnerStatusReader.Read(files).Display);
        }

        files.WritePermission(new PendingPermission("01Q", "Bash", T0));
        var dead = RunnerStatusReader.Read(files);
        Assert.Equal(DisplayState.RunnerGone, dead.Display);
        Assert.Null(dead.PermissionQuestionId);
    }

    [Fact]
    public void The_session_lock_held_outside_a_turn_is_attached()
    {
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");
        files.WriteState(State(RunnerStatus.Waiting));
        using var runner = files.TryLockRunner();
        using var session = files.TryLockSession();

        Assert.Equal(DisplayState.Attached, RunnerStatusReader.Read(files).Display);
        Assert.Equal("attached", RunnerStatusReader.Read(files).StateName);

        files.WriteState(State(RunnerStatus.Running));
        Assert.Equal(DisplayState.Running, RunnerStatusReader.Read(files).Display);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("""{"agent":"be-dev","state":99}""")]
    public void A_bad_state_file_is_unknown_with_an_error_naming_the_file(string content)
    {
        // T-17 review: one bad runner must not hide the others (team runners, the 006 console).
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");
        files.EnsureDirectory();
        File.WriteAllText(files.StatePath, content);

        var view = RunnerStatusReader.Read(files);

        Assert.Null(view.State);
        Assert.Equal(DisplayState.Unknown, view.Display);
        Assert.Equal("unknown", view.StateName);
        Assert.Equal("unknown", view.Label);
        Assert.Contains("Invalid runner file", view.Error, StringComparison.Ordinal);
        Assert.Contains(files.StatePath, view.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unreadable_state_path_is_unknown_with_an_error_naming_the_file()
    {
        // Tester: a directory where state.json should be (access error, not JSON) must not escape either.
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");
        Directory.CreateDirectory(files.StatePath);

        var view = RunnerStatusReader.Read(files);

        Assert.Equal(DisplayState.Unknown, view.Display);
        Assert.Contains("Unreadable runner file", view.Error, StringComparison.Ordinal);
        Assert.Contains(files.StatePath, view.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_unusable_lock_path_is_unknown_with_an_error_naming_it(bool runnerLock)
    {
        // Architect (T-17): the lock probes must not escape either (here a directory where the lock file goes).
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");
        files.WriteState(State(RunnerStatus.Waiting));
        var path = runnerLock ? files.RunnerLockPath : files.SessionLockPath;
        Directory.CreateDirectory(path);
        using var runner = runnerLock ? null : files.TryLockRunner();

        var view = RunnerStatusReader.Read(files);

        Assert.Equal(DisplayState.Unknown, view.Display);
        Assert.NotNull(view.State);
        Assert.Contains("Unreadable runner file", view.Error, StringComparison.Ordinal);
        Assert.Contains(path, view.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unreadable_permission_path_is_no_question()
    {
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");
        files.WriteState(State(RunnerStatus.Running));
        Directory.CreateDirectory(files.PermissionPath);
        using var runner = files.TryLockRunner();

        var view = RunnerStatusReader.Read(files);

        Assert.Equal(DisplayState.Running, view.Display);
        Assert.Null(view.PermissionQuestionId);
    }

    [Fact]
    public void A_bad_permission_file_is_no_question()
    {
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");
        files.WriteState(State(RunnerStatus.Running));
        File.WriteAllText(files.PermissionPath, "{ not json");
        using var runner = files.TryLockRunner();

        var view = RunnerStatusReader.Read(files);

        Assert.Equal(DisplayState.Running, view.Display);
        Assert.Null(view.PermissionQuestionId);
        Assert.Null(view.Error);
    }
}
