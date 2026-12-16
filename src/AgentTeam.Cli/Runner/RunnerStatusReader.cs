namespace AgentTeam.Cli.Runner;

/// <summary>The state `team runners` shows for a runner (specs/005 contracts/cli.md), derived from its files.</summary>
public enum DisplayState
{
    Stopped,

    /// <summary>state.json says the runner is live but nobody holds runner.lock: it died without writing stopped.</summary>
    RunnerGone,
    Starting,
    Waiting,
    Running,

    /// <summary>The live runner waits on a permission question (permission.json has a question id).</summary>
    Permission,

    /// <summary>The live runner is outside a turn and someone (team attach) holds the session lock.</summary>
    Attached,
    Paused,
    Failed,
}

/// <summary>What the runner files say about one runner: its state.json (if any), the derived state, the open question.</summary>
public sealed record RunnerStatusView(RunnerState? State, DisplayState Display, string? PermissionQuestionId)
{
    /// <summary>The `state` of `team runners --json`: a runner gone reads as stopped.</summary>
    public string StateName => Display switch
    {
        DisplayState.RunnerGone => "stopped",
        _ => Display.ToString().ToLowerInvariant(),
    };

    /// <summary>The STATE cell of the `team runners` table.</summary>
    public string Label => Display == DisplayState.RunnerGone ? "stopped (runner gone)" : StateName;
}

/// <summary>Reads a runner's status from its folder (T-17: extracted from RunnerCommands.Describe; no side effects).</summary>
public static class RunnerStatusReader
{
    public static RunnerStatusView Read(RunnerFiles files)
    {
        var state = files.ReadState();
        var live = files.IsRunnerLocked();
        var question = live && files.ReadPermission() is { QuestionId: { } id } ? id : null;
        var gone = state is not null && !live
            && state.State is RunnerStatus.Starting or RunnerStatus.Waiting or RunnerStatus.Running or RunnerStatus.Paused;
        var display = state is null ? DisplayState.Stopped
            : gone ? DisplayState.RunnerGone
            : question is not null ? DisplayState.Permission
            : live && state.State != RunnerStatus.Running && files.IsSessionLocked() ? DisplayState.Attached
            : FromState(state.State);
        return new RunnerStatusView(state, display, question);
    }

    private static DisplayState FromState(RunnerStatus status) => status switch
    {
        RunnerStatus.Starting => DisplayState.Starting,
        RunnerStatus.Waiting => DisplayState.Waiting,
        RunnerStatus.Running => DisplayState.Running,
        RunnerStatus.Permission => DisplayState.Permission,
        RunnerStatus.Attached => DisplayState.Attached,
        RunnerStatus.Paused => DisplayState.Paused,
        RunnerStatus.Stopped => DisplayState.Stopped,
        RunnerStatus.Failed => DisplayState.Failed,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };
}
