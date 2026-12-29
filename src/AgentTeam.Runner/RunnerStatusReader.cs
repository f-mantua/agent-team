namespace AgentTeam.Runner;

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

    /// <summary>state.json cannot be read (see <see cref="RunnerStatusView.Error"/>).</summary>
    Unknown,
}

/// <summary>
/// What the runner files say about one runner: its state.json (if any), the derived state, the open question, and why
/// the state is unknown when state.json cannot be read.
/// </summary>
public sealed record RunnerStatusView(RunnerState? State, DisplayState Display, string? PermissionQuestionId, string? Error = null,
    string? PermissionPhase = null)
{
    /// <summary>The `state` of `team runners --json`: a runner gone reads as stopped.</summary>
    public string StateName => Display switch
    {
        DisplayState.RunnerGone => "stopped",
        _ => Display.ToString().ToLowerInvariant(),
    };

    /// <summary>The STATE cell of the `team runners` table.</summary>
    public string Label => Display == DisplayState.RunnerGone ? "stopped (runner gone)"
        : Display == DisplayState.Attached ? $"attached ({State?.PendingMessages.Count ?? 0} held)"
        : Display == DisplayState.Permission && PermissionPhase is not null ? $"permission ({PermissionPhase})" : StateName;
}

/// <summary>
/// Reads a runner's status from its folder (T-17: extracted from RunnerCommands.Describe; no side effects). Never
/// throws for a bad file: an unreadable state.json or a lock file that cannot be probed is
/// <see cref="DisplayState.Unknown"/> with the error, an unreadable permission.json is no question, so one bad runner
/// does not hide the others.
/// </summary>
public static class RunnerStatusReader
{
    public static RunnerStatusView Read(RunnerFiles files)
    {
        RunnerState? state;
        try
        {
            state = files.ReadState();
        }
        catch (RunnerException ex)
        {
            return new RunnerStatusView(null, DisplayState.Unknown, null, ex.Message);
        }
        try
        {
            var live = files.IsRunnerLocked();
            var pending = live ? files.TryReadPermission() : null;
            var question = pending?.QuestionId;
            // 010: the agent can write the file, so only the known words are shown.
            var phase = pending is { PermissionId: not null, Phase: "lead" or "undo" or "human" } ? pending.Phase : null;
            var gone = state is not null && !live
                && state.State is RunnerStatus.Starting or RunnerStatus.Waiting or RunnerStatus.Running or RunnerStatus.Paused;
            var display = state is null ? DisplayState.Stopped
                : gone ? DisplayState.RunnerGone
                : question is not null || pending?.PermissionId is not null ? DisplayState.Permission
                : live && state.State != RunnerStatus.Running && files.IsSessionLocked() ? DisplayState.Attached
                : FromState(state.State);
            return new RunnerStatusView(state, display, question, PermissionPhase: phase);
        }
        catch (RunnerException ex)
        {
            // A lock file that cannot be probed (architect, T-17): the state is read, but whether it is live is unknown.
            return new RunnerStatusView(state, DisplayState.Unknown, null, ex.Message);
        }
    }

    private static DisplayState FromState(RunnerStatus status) => status switch
    {
        RunnerStatus.Starting => DisplayState.Starting,
        RunnerStatus.Waiting => DisplayState.Waiting,
        RunnerStatus.Running => DisplayState.Running,
        RunnerStatus.Paused => DisplayState.Paused,
        RunnerStatus.Stopped => DisplayState.Stopped,
        RunnerStatus.Failed => DisplayState.Failed,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };
}
