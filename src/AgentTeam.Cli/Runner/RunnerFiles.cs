using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentTeam.Cli.Runner;

public enum RunnerStatus { Starting, Waiting, Running, Permission, Attached, Paused, Stopped, Failed }

public sealed record LastTurn
{
    public required DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? EndedAt { get; init; }
    public int? ExitCode { get; init; }
    public TurnOutcome? Outcome { get; init; }
    public decimal? CostUsd { get; init; }
}

public sealed record RunnerState
{
    public required string Agent { get; init; }
    public required string ProjectId { get; init; }
    public required string Cli { get; init; }
    public string? CliVersion { get; init; }
    public required int Pid { get; init; }
    public required RunnerStatus State { get; init; }
    public required DateTimeOffset Since { get; init; }
    public required string SessionId { get; init; }
    public bool SessionCreated { get; init; }
    public bool TurnInProgress { get; init; }
    public LastTurn? LastTurn { get; init; }
    public IReadOnlyList<DateTimeOffset> TurnStarts { get; init; } = [];
    public int ConsecutiveFailures { get; init; }
    public string? LastError { get; init; }
}

public sealed record StopRequest(bool Now, DateTimeOffset At);

public sealed record RunnerAgent(string ProjectId, string ServerUrl, AgentSpec Agent);

public sealed record PendingPermission(string QuestionId, string Tool, DateTimeOffset Since);

public sealed class FileLock : IDisposable
{
    public void Dispose() => throw new NotImplementedException();
}

public sealed record RunnerFiles
{
    public static JsonSerializerOptions JsonOptions { get; } = new();
    public string Directory => throw new NotImplementedException();
    public string Agent => throw new NotImplementedException();
    public string RunnerLockPath => throw new NotImplementedException();
    public string SessionLockPath => throw new NotImplementedException();
    public string StatePath => throw new NotImplementedException();
    public string StopPath => throw new NotImplementedException();
    public string PermissionPath => throw new NotImplementedException();
    public string LogPath => throw new NotImplementedException();
    public string RotatedLogPath => throw new NotImplementedException();
    public string AgentPath => throw new NotImplementedException();
    public long LogLimitBytes { get; init; }
    public static RunnerFiles For(string dataDirectory, string projectId, string agent, TimeProvider? time = null) => throw new NotImplementedException();
    public static RunnerFiles At(string directory, TimeProvider? time = null) => throw new NotImplementedException();
    public static IReadOnlyList<RunnerFiles> ForProject(string dataDirectory, string projectId) => throw new NotImplementedException();
    public void EnsureDirectory() => throw new NotImplementedException();
    public RunnerState? ReadState() => throw new NotImplementedException();
    public void WriteState(RunnerState state) => throw new NotImplementedException();
    public FileLock? TryLockRunner() => throw new NotImplementedException();
    public bool IsRunnerLocked() => throw new NotImplementedException();
    public FileLock? TryLockSession() => throw new NotImplementedException();
    public bool IsSessionLocked() => throw new NotImplementedException();
    public Task<FileLock> WaitSessionLockAsync(TimeSpan poll, TimeProvider time, CancellationToken ct) => throw new NotImplementedException();
    public void RequestStop(StopRequest request) => throw new NotImplementedException();
    public StopRequest? ReadStop() => throw new NotImplementedException();
    public void ClearStop() => throw new NotImplementedException();
    public void WriteAgent(RunnerAgent agent) => throw new NotImplementedException();
    public RunnerAgent? ReadAgent() => throw new NotImplementedException();
    public void WritePermission(PendingPermission permission) => throw new NotImplementedException();
    public PendingPermission? ReadPermission() => throw new NotImplementedException();
    public void ClearPermission() => throw new NotImplementedException();
    public void AppendLog(JsonObject entry) => throw new NotImplementedException();
    public void LogEvent(string name, JsonObject? fields = null) => throw new NotImplementedException();
    public void LogCli(int turn, string line, bool stderr) => throw new NotImplementedException();
    public IReadOnlyList<string> LogFiles() => throw new NotImplementedException();
}
