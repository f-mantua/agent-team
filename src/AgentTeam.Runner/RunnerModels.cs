namespace AgentTeam.Runner;

// The runner folder's file formats (specs/005-agent-autostart/contracts/runner.md, agents-file.md) and the types they
// hold. T-17 (R-01): moved here from AgentTeam.Cli (RunnerFiles.cs, Runner/Contracts.cs, ProcessGroups.cs,
// WiderPermissions.cs) unchanged; change them only through the architect.

/// <summary>Permission profile of an agent (contracts/adapters.md).</summary>
public enum PermissionProfile
{
    Ask,
    Edits,
    ReadOnly,
    Trusted,
}

/// <summary>
/// `delegation` of an agent (specs/010 contracts/delegation.md §1), project and agent settings already joined. The
/// default is everything off, as before the feature.
/// </summary>
public sealed record DelegationSettings
{
    /// <summary>The category that is always escalated (FR-013).</summary>
    public const string WiderPermissions = "wider-permissions";

    /// <summary>The categories with built-in detection; all of them are escalated unless the project says otherwise.</summary>
    public static readonly IReadOnlyList<string> DefaultCategories = ["push", "delete-outside", "secrets", "network", WiderPermissions];

    public bool Lead { get; init; }
    public bool Autopilot { get; init; }

    /// <summary>One of the routes is on: `team permit` classifies the agent's actions.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsOn => Lead || Autopilot;
    public int LeadTimeoutMinutes { get; init; } = 5;
    public int UndoSeconds { get; init; } = 30;

    /// <summary>Command prefixes autopilot may approve, words separated by one space.</summary>
    public IReadOnlyList<string> Commands { get; init; } = [];

    /// <summary>The categories that go to the human for this agent: the project's list and the agent's additions.</summary>
    public IReadOnlyList<string> Escalate { get; init; } = DefaultCategories;

    /// <summary>The project's own categories: command prefixes by name.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Categories { get; init; } = new Dictionary<string, IReadOnlyList<string>>();
}

/// <summary>One agent of `.team/agents.json`, with the defaults already applied (contracts/agents-file.md).</summary>
public sealed record AgentSpec
{
    public required string Name { get; init; }
    public required string Role { get; init; }
    public string Team { get; init; } = "default";

    /// <summary>`claude` or `copilot`: the key of the CLI adapter to use.</summary>
    public required string Cli { get; init; }

    public string? Model { get; init; }

    /// <summary>`minimal|low|medium|high|xhigh`, only for CLIs that take one (codex); null = the CLI's default (008).</summary>
    public string? ReasoningEffort { get; init; }

    /// <summary>Absolute working folder of the agent's CLI.</summary>
    public required string Workdir { get; init; }

    public PermissionProfile Permissions { get; init; } = PermissionProfile.Ask;
    public IReadOnlyList<string> Allow { get; init; } = [];
    public IReadOnlyList<string> Deny { get; init; } = [];
    public bool AcceptRisk { get; init; }
    public AgentTeam.Contracts.UsageLimits? UsageLimits { get; init; }
    public bool NewSession { get; init; }
    public long? RotateAbove { get; init; }
    public int? FreshAfterIdleMinutes { get; init; }
    public long PolicyRevision { get; init; }
    public int MaxTurnsPerHour { get; init; } = 20;
    public int PermissionTimeoutMinutes { get; init; } = 15;
    public int TurnTimeoutMinutes { get; init; } = 60;
    public DelegationSettings Delegation { get; init; } = new();

    /// <summary>The longest `team permit` waits for an answer: the human's limit and, with delegation, the lead's and the undo window.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int LongestPermissionMinutes =>
        PermissionTimeoutMinutes + (Delegation.IsOn ? Delegation.LeadTimeoutMinutes + (Delegation.UndoSeconds + 59) / 60 : 0);
}

/// <summary>How a turn ended (contracts/runner.md, state.json lastTurn.outcome).</summary>
public enum TurnOutcome
{
    Ok,
    Failed,
    AuthFailed,
    Timeout,
    Interrupted,
}

/// <summary>
/// A turn's CLI process (Unix: the leader of its own process group) and when it started: the start time tells it apart
/// from a later process that got the same id.
/// </summary>
public sealed record CliProcess(int Id, DateTimeOffset StartedAt);

/// <summary>The permissions a runner was started with (state.json `grantedPermissions`), compared at the next up/restart.</summary>
public sealed record GrantedPermissions
{
    public long? RotateAbove { get; init; }
    public int? FreshAfterIdleMinutes { get; init; }
    public AgentTeam.Contracts.UsageLimits? UsageLimits { get; init; }
    public PermissionProfile Permissions { get; init; } = PermissionProfile.Ask;
    public bool AcceptRisk { get; init; }
    public IReadOnlyList<string> Allow { get; init; } = [];
    public IReadOnlyList<string> Deny { get; init; } = [];
    public string? Model { get; init; }

    /// <summary>The CLI the runner started (claude, copilot): another CLI has other rules and defaults.</summary>
    public string? Cli { get; init; }

    /// <summary>
    /// Absolute working folder, links resolved at start: `edits` accepts writes and every profile reads inside it.
    /// Resolved so that retargeting a link in the path later does not keep the same string for another folder.
    /// </summary>
    public string? Workdir { get; init; }

    /// <summary>010: absent in a state written before the feature = off.</summary>
    public DelegationSettings Delegation { get; init; } = new();
}

/// <summary>
/// `state` of state.json (specs/005 contracts/runner.md), as the runner writes it; `permission`, `attached` and
/// `unknown` exist only for display (<see cref="DisplayState"/>).
/// </summary>
public enum RunnerStatus
{
    Starting,
    Waiting,
    Running,
    Paused,
    Stopped,
    Failed,
}

/// <summary>`lastTurn` of state.json.</summary>
public sealed record LastTurn
{
    public required DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? EndedAt { get; init; }
    public int? ExitCode { get; init; }
    public TurnOutcome? Outcome { get; init; }
    public decimal? CostUsd { get; init; }
}

/// <summary>`state.json`: written by the runner only, read by `runners`, `attach`, `stop`, `logs`.</summary>
public sealed record RunnerState
{
    public PendingUsage? Usage { get; init; }
    public required string Agent { get; init; }
    public required string ProjectId { get; init; }
    public required string Cli { get; init; }
    public string? CliVersion { get; init; }
    public required int Pid { get; init; }
    public required RunnerStatus State { get; init; }
    public required DateTimeOffset Since { get; init; }

    /// <summary>Latest measured session context, cleared on rotation.</summary>
    public long? ContextTokens { get; init; }

    /// <summary>A rotation the server has not been told about yet (retire its context): replayed on the next start.</summary>
    public bool ContextRetirePending { get; init; }
    public required string SessionId { get; init; }

    public DateTimeOffset? SessionStartedAt { get; init; }
    public DateTimeOffset? LastResetAt { get; init; }
    public string? LastResetReason { get; init; }
    public int ResetsToday { get; init; }
    public int ResetsOn(DateTimeOffset now) => LastResetAt?.UtcDateTime.Date == now.UtcDateTime.Date ? ResetsToday : 0;

    /// <summary>True after the first turn that exits 0; until then each turn creates the session again.</summary>
    public bool SessionCreated { get; init; }

    /// <summary>True from just before the CLI starts until its outcome is written: on start, a crash mid-turn (FR-013).</summary>
    public bool TurnInProgress { get; init; }

    public LastTurn? LastTurn { get; init; }

    /// <summary>Turn start times within the last 60 minutes (maxTurnsPerHour).</summary>
    public IReadOnlyList<DateTimeOffset> TurnStarts { get; init; } = [];

    public int ConsecutiveFailures { get; init; }
    public string? LastError { get; init; }

    /// <summary>The permissions this runner was started with: up/restart ask before starting with wider ones (T-9).</summary>
    public GrantedPermissions? GrantedPermissions { get; init; }

    /// <summary>
    /// Messages delivered to this runner whose turn has not succeeded yet (PR #14): set at delivery, cleared when their
    /// turn ends ok; the next start recovers them even when turnInProgress is false.
    /// </summary>
    public IReadOnlyList<string> PendingMessages { get; init; } = [];

    /// <summary>The CLI of the turn in progress (PR #14): a runner killed mid-turn leaves it running.</summary>
    public CliProcess? CliProcess { get; init; }
}

/// <summary>`stop`: present = stop request; <paramref name="Now"/> interrupts the turn.</summary>
public sealed record StopRequest(bool Now, DateTimeOffset At);

/// <summary>`interrupt`: present = interrupt the turn in progress (`team attach --now`); deleted by the runner.</summary>
public sealed record InterruptRequest(string By, DateTimeOffset At);

/// <summary>`agent.json`, written by the runner at start: what `team permit` reads.</summary>
public sealed record RunnerAgent(string ProjectId, string ServerUrl, AgentSpec Agent);

/// <summary>
/// `permission.json`. <c>QuestionId</c>/<c>Tool</c>/<c>Since</c>: the question `team permit` is waiting on (pauses the
/// turn clock). <c>Expired</c>: questions denied on timeout whose notice to human is not sent yet (T-14, pr-t14
/// review 2); they never pause the clock and a new question never drops them. No question and no expired: no file.
/// 010: with delegation on, <c>PermissionId</c> names the open request instead of a question, and <c>Phase</c> who it waits
/// for: `lead`, `undo` or `human`.
/// </summary>
public sealed record PendingPermission(string? QuestionId, string? Tool, DateTimeOffset? Since, IReadOnlyList<string>? Expired = null,
    string? PermissionId = null, string? Phase = null);

/// <summary>An exclusive OS lock on a file, held until disposed (or until the process dies).</summary>
public sealed class FileLock(FileStream stream) : IDisposable
{
    public void Dispose() => stream.Dispose();
}

/// <summary>
/// The usage attempt of the current turn. <c>Launched</c>: admitted and the CLI started, so it did work that must be
/// settled (as incomplete after a crash) whatever admission would say now (T-31 review 3).
/// </summary>
public sealed record PendingUsage(string Id, AgentTeam.Contracts.AttemptStart Start, AgentTeam.Contracts.AttemptFinish? Finish = null,
    bool Launched = false);
