namespace AgentTeam.Contracts;

/// <summary>Where a runner log line comes from (007 data-model.md RunnerLogLine.kind).</summary>
public enum RunnerLogKind
{
    /// <summary>A readable line of what the CLI did (the `team logs` text).</summary>
    Cli,

    /// <summary>The runner's own entry (turn start/end, backoff, …).</summary>
    Runner,

    /// <summary>Lines the runner dropped (its queue was full); the text says how many.</summary>
    Gap,
}

/// <summary>
/// One line of the runner log. In an upload `Seq` is not used; the server assigns it (increasing per agent) and returns it
/// when the log is read.
/// </summary>
public sealed record RunnerLogLineDto
{
    public long Seq { get; init; }
    public required DateTimeOffset At { get; init; }
    public int? Turn { get; init; }
    public required RunnerLogKind Kind { get; init; }
    public required string Text { get; init; }
}

/// <summary>A turn of the runner as the board shows it.</summary>
public sealed record RunnerTurnDto
{
    public required int Turn { get; init; }
    /// <summary>When the runner life that ran the turn started; filled by the server (turn numbers restart at every start).</summary>
    public DateTimeOffset? RunnerStartedAt { get; init; }
    public required DateTimeOffset StartedAt { get; init; }
    /// <summary>Null while the turn is running.</summary>
    public DateTimeOffset? EndedAt { get; init; }
    /// <summary>The runner's turn outcome (`ok`, `failed`, …), null while running.</summary>
    public string? Outcome { get; init; }
    public int? ExitCode { get; init; }
    public decimal? CostUsd { get; init; }
}

/// <summary>POST agents/{name}/runner-log: at most 200 lines per call; text over 4000 characters is cut.</summary>
public sealed record RunnerLogUploadRequest
{
    public const int MaxLines = 200;
    public const int MaxTextLength = 4000;

    /// <summary>When this runner started (turn numbers restart at every start).</summary>
    public required DateTimeOffset RunnerStartedAt { get; init; }

    /// <summary>Lines the runner dropped before these ones; stored as a `gap` line when &gt; 0.</summary>
    public int Gap { get; init; }

    public IReadOnlyList<RunnerLogLineDto> Lines { get; init; } = [];
    public IReadOnlyList<RunnerTurnDto> Turns { get; init; } = [];
}

/// <summary>The sequence number of the last stored line (0 when none).</summary>
public sealed record RunnerLogUploadResponse(long LastSeq);

/// <summary>GET agents/{name}/runner-log. `HasRunner` is false when the agent never uploaded anything.</summary>
public sealed record RunnerLogDto
{
    public IReadOnlyList<RunnerLogLineDto> Lines { get; init; } = [];
    public bool HasRunner { get; init; }
}

/// <summary>GET agents/{name}/runner-turns: newest first, at most 50.</summary>
public sealed record RunnerTurnsDto(IReadOnlyList<RunnerTurnDto> Turns);
