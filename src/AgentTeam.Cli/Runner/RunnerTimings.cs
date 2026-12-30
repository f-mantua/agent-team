using AgentTeam.Cli.Config;

namespace AgentTeam.Cli.Runner;

/// <summary>The runner's timings: the spec values by default (FR-010..FR-014); tests scale them down.</summary>
public sealed record RunnerTimings
{
    /// <summary>Wait before retrying a failed turn, by failure number (the last value repeats).</summary>
    public IReadOnlyList<TimeSpan> TurnBackoff { get; init; } = [TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2)];

    /// <summary>Wait before trying an unreachable server again (the last value repeats).</summary>
    public IReadOnlyList<TimeSpan> ServerBackoff { get; init; } = [TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(8)];

    /// <summary>Consecutive failed turns after which the runner stops in state failed.</summary>
    public int MaxConsecutiveFailures { get; init; } = 3;

    /// <summary>Window of <see cref="AgentSpec.MaxTurnsPerHour"/>.</summary>
    public TimeSpan RateWindow { get; init; } = TimeSpan.FromMinutes(60);

    /// <summary>Unit of <see cref="AgentSpec.TurnTimeoutMinutes"/>.</summary>
    public TimeSpan TurnTimeoutUnit { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>How often the stop and interrupt files are checked.</summary>
    public TimeSpan Poll { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Longest single long-poll on the inbox.</summary>
    public TimeSpan WaitPerCall { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Unit of <see cref="AgentSpec.PermissionTimeoutMinutes"/>: the longest the turn clock pauses for one question.</summary>
    public TimeSpan PermissionTimeoutUnit { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>After a turn interrupted by `attach --now`: how long the runner leaves the session lock to attach.</summary>
    public TimeSpan AttachYield { get; init; } = TimeSpan.FromSeconds(10);

    public TimeSpan AttachRefresh { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan AttachNotice { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// 010 research R5: how often a turn shows the server a sign of life. Well under PermissionService.TurnSilence, after
    /// which a lead in a turn no longer counts as there.
    /// </summary>
    public TimeSpan Heartbeat { get; init; } = TimeSpan.FromSeconds(10);
}
