namespace AgentTeam.Cli.Runner;

// Shared contracts of feature 005 (specs/005-agent-autostart/contracts/). Types only, no behavior:
// be-dev implements the runner against them, fe-dev the adapters and permit, the tester the fakes.
// Change them only through the architect (they are the boundary between parallel work).
// PermissionProfile, AgentSpec and TurnOutcome are in AgentTeam.Runner (RunnerModels.cs) since T-17.

/// <summary>A process to start: program, arguments (never a shell string), folder and extra variables.</summary>
public sealed record CliInvocation(
    string FileName,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    IReadOnlyDictionary<string, string> Environment);

/// <summary>What the runner asks an adapter for: one turn (or an attach, which ignores <see cref="Prompt"/>).</summary>
public sealed record TurnRequest
{
    public required AgentSpec Agent { get; init; }

    /// <summary>
    /// The agent's session id, chosen by the runner (a UUID). Empty on the turn that creates the session when the CLI
    /// chooses the id itself (<see cref="ICliAdapter.SessionIdFromCli"/>, 008 research R1).
    /// </summary>
    public required string SessionId { get; init; }

    /// <summary>True on the turn that creates the session (`--session-id`), false to resume it.</summary>
    public required bool CreateSession { get; init; }

    public string Prompt { get; init; } = "";

    /// <summary>Full path of the running `team` executable (for the permit MCP server and the hook).</summary>
    public required string TeamExecutable { get; init; }

    /// <summary>Full path of the CLI executable, as resolved on PATH.</summary>
    public required string CliExecutable { get; init; }
}

/// <summary>What an adapter reads from a finished turn's output.</summary>
public sealed record TurnReport
{
    public AgentTeam.Contracts.UsageTokens? Tokens { get; init; }
    public string? LimitReset { get; init; }
    public long? ContextTokens { get; init; }
    public required TurnOutcome Outcome { get; init; }

    /// <summary>Session id reported by the CLI, if any (the runner checks it equals its own).</summary>
    public string? SessionId { get; init; }

    public decimal? CostUsd { get; init; }

    /// <summary>One-line reason when the outcome is not <see cref="TurnOutcome.Ok"/>.</summary>
    public string? Error { get; init; }
}

/// <summary>One agent CLI (Claude Code, Copilot CLI): pure translation, no process and no I/O (contracts/adapters.md).</summary>
public interface ICliAdapter
{
    ProviderDescriptor Descriptor { get; }

    /// <summary>Value of <see cref="AgentSpec.Cli"/> this adapter serves.</summary>
    string Cli => Descriptor.Id;

    /// <summary>Executable name looked up on PATH (without extension).</summary>
    string ExecutableName { get; }

    Version MinimumVersion { get; }

    /// <summary>Errors for the parts of <paramref name="agent"/> this CLI cannot honour, as (field, message); empty when valid.</summary>
    IReadOnlyList<(string Field, string Message)> Validate(AgentSpec agent);

    /// <summary>Version from the output of `&lt;cli&gt; --version`; null when it cannot be read.</summary>
    Version? ParseVersion(string versionOutput);

    /// <summary>A headless turn with the profile's explicit flags.</summary>
    CliInvocation BuildTurn(TurnRequest request);

    /// <summary>The interactive CLI on the same session, same flags (team attach).</summary>
    CliInvocation BuildAttach(TurnRequest request);

    /// <summary>Outcome of a finished turn from its stdout/stderr lines and exit code.</summary>
    TurnReport Summarize(IReadOnlyList<string> stdout, IReadOnlyList<string> stderr, int exitCode);

    /// <summary>One readable line for `team logs`, or null to skip the line.</summary>
    string? Describe(string stdoutLine);

    /// <summary>
    /// True when the CLI chooses the session id (Codex `thread_id`): the runner starts the first turn without an id and
    /// takes it from <see cref="SessionIdFrom"/> while the turn streams (008 research R1). False: the runner chooses.
    /// </summary>
    bool SessionIdFromCli => Descriptor.Session == SessionIdSource.Cli;

    /// <summary>The session id a stdout line reports (Codex `thread.started`), else null. Only used when <see cref="SessionIdFromCli"/>.</summary>
    string? SessionIdFrom(string stdoutLine) => null;
}

/// <summary>How a process ended.</summary>
public sealed record ProcessResult(int ExitCode, bool Canceled);

/// <summary>Starts processes for the runner; the real one in Runner/ProcessHost.cs, fakes in tests.</summary>
public interface IProcessHost
{
    /// <summary>
    /// Runs a headless turn, calling the callbacks for each output line. When <paramref name="ct"/> is canceled
    /// the process gets an interrupt (SIGINT / Ctrl+Break) and, after a grace period, its whole tree is killed;
    /// the result then has <see cref="ProcessResult.Canceled"/> = true.
    /// </summary>
    Task<ProcessResult> RunAsync(CliInvocation invocation, Action<string> onStdout, Action<string> onStderr, CancellationToken ct);

    /// <summary>Runs an interactive process attached to this console (team attach); returns its exit code.</summary>
    Task<int> RunInteractiveAsync(CliInvocation invocation, CancellationToken ct);

    /// <summary>Starts a process that outlives this one (team up → run-agent); returns its pid.</summary>
    int StartDetached(CliInvocation invocation);
}
