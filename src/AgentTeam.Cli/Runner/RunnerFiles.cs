using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using AgentTeam.Contracts;
using AgentTeam.Core.Domain;
using AgentTeam.Storage.Sqlite;

namespace AgentTeam.Cli.Runner;

/// <summary>`state` of state.json (specs/005 contracts/runner.md). <c>Permission</c> and <c>Attached</c> are derived for display.</summary>
public enum RunnerStatus
{
    Starting,
    Waiting,
    Running,
    Permission,
    Attached,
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
    public required string Agent { get; init; }
    public required string ProjectId { get; init; }
    public required string Cli { get; init; }
    public string? CliVersion { get; init; }
    public required int Pid { get; init; }
    public required RunnerStatus State { get; init; }
    public required DateTimeOffset Since { get; init; }

    /// <summary>Chosen by the runner before the first turn, never changes.</summary>
    public required string SessionId { get; init; }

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
/// </summary>
public sealed record PendingPermission(string? QuestionId, string? Tool, DateTimeOffset? Since, IReadOnlyList<string>? Expired = null);

/// <summary>An exclusive OS lock on a file, held until disposed (or until the process dies).</summary>
public sealed class FileLock(FileStream stream) : IDisposable
{
    public void Dispose() => stream.Dispose();
}

/// <summary>
/// The files of one runner in `&lt;DataDirectory&gt;/runners/&lt;projectId&gt;/&lt;agent&gt;/` (specs/005 contracts/runner.md).
/// Folders 700 and files 600 on Unix; JSON files are written atomically (temporary file + rename).
/// </summary>
public sealed partial record RunnerFiles
{
    public const long DefaultLogLimitBytes = 10L * 1024 * 1024;
    private const string RunnersFolder = "runners";
    private const int ReplaceAttempts = 10;

    private RunnerFiles(string directory, TimeProvider? time)
    {
        Directory = directory;
        Time = time ?? TimeProvider.System;
    }

    /// <summary>JSON of the runner files: camelCase, nulls written, states and outcomes as in the contract.</summary>
    public static JsonSerializerOptions JsonOptions { get; } = CreateJsonOptions();

    private static readonly JsonSerializerOptions LogJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public string Directory { get; }

    /// <summary>Clock of the log timestamps.</summary>
    public TimeProvider Time { get; init; }

    /// <summary>Size at which log.jsonl is rotated to log.1.jsonl.</summary>
    public long LogLimitBytes { get; init; } = DefaultLogLimitBytes;

    public string Agent => Path.GetFileName(Directory);
    public string RunnerLockPath => Path.Combine(Directory, "runner.lock");
    public string SessionLockPath => Path.Combine(Directory, "session.lock");
    public string StatePath => Path.Combine(Directory, "state.json");
    public string StopPath => Path.Combine(Directory, "stop");
    public string InterruptPath => Path.Combine(Directory, "interrupt");
    public string PermissionPath => Path.Combine(Directory, "permission.json");
    public string AgentPath => Path.Combine(Directory, "agent.json");

    /// <summary>The agent as `up`/`restart` confirmed it, for the `run-agent` they start (PR #14): read once, then deleted.</summary>
    public string SpecPath => Path.Combine(Directory, "spec.json");
    public string LogPath => Path.Combine(Directory, "log.jsonl");
    public string RotatedLogPath => Path.Combine(Directory, "log.1.jsonl");

    /// <summary>Held across the size check, rotation and write of log.jsonl, by every writer process (PR #14).</summary>
    public string LogLockPath => Path.Combine(Directory, "log.lock");

    /// <summary>How long a log writer waits for another one before writing anyway (a log line never blocks a turn).</summary>
    public static readonly TimeSpan LogLockWait = TimeSpan.FromSeconds(2);

    /// <summary>The runner folder of <paramref name="agent"/> in <paramref name="projectId"/> (not created).</summary>
    public static RunnerFiles For(string dataDirectory, string projectId, string agent, TimeProvider? time = null)
    {
        if (!Names.IsValidAgentSegment(agent ?? ""))
        {
            throw new ArgumentException($"Invalid agent name for a runner folder: '{agent}'.", nameof(agent));
        }
        return new RunnerFiles(Path.Combine(ProjectFolder(dataDirectory, projectId), agent!), time);
    }

    /// <summary>A runner folder given by its path (`team permit`: AGENT_TEAM_RUNNER_DIR).</summary>
    public static RunnerFiles At(string directory, TimeProvider? time = null) =>
        new(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)), time);

    /// <summary>The runner folders of a project, by agent name.</summary>
    public static IReadOnlyList<RunnerFiles> ForProject(string dataDirectory, string projectId, TimeProvider? time = null)
    {
        var folder = ProjectFolder(dataDirectory, projectId);
        if (!System.IO.Directory.Exists(folder))
        {
            return [];
        }
        return System.IO.Directory.GetDirectories(folder)
            .Select(Path.GetFileName)
            .Where(name => Names.IsValidAgentSegment(name!))
            .Order(StringComparer.Ordinal)
            .Select(name => new RunnerFiles(Path.Combine(folder, name!), time))
            .ToList();
    }

    /// <summary>Creates the folder (and runners/, runners/&lt;projectId&gt;/) accessible to the owner only.</summary>
    public void EnsureDirectory()
    {
        var project = Path.GetDirectoryName(Directory)!;
        FilePermissions.OwnerOnlyFolder(Path.GetDirectoryName(project)!);
        FilePermissions.OwnerOnlyFolder(project);
        FilePermissions.OwnerOnlyFolder(Directory);
    }

    public RunnerState? ReadState() => Read<RunnerState>(StatePath);

    public void WriteState(RunnerState state) => Write(StatePath, state);

    /// <summary>The one-runner-per-agent lock (FR-005); null when another process (or holder) has it.</summary>
    public FileLock? TryLockRunner() => TryLock(RunnerLockPath);

    public bool IsRunnerLocked() => IsLocked(RunnerLockPath);

    /// <summary>The CLI session lock: held by the runner during a turn and by attach while attached.</summary>
    public FileLock? TryLockSession() => TryLock(SessionLockPath);

    public bool IsSessionLocked() => IsLocked(SessionLockPath);

    /// <summary>Tries the session lock every <paramref name="poll"/> until it is free.</summary>
    public async Task<FileLock> WaitSessionLockAsync(TimeSpan poll, TimeProvider time, CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (TryLockSession() is { } acquired)
            {
                return acquired;
            }
            await Task.Delay(poll, time, ct);
        }
    }

    public void RequestStop(StopRequest request) => Write(StopPath, request);

    public StopRequest? ReadStop() => Read<StopRequest>(StopPath);

    public void ClearStop() => File.Delete(StopPath);

    public void RequestInterrupt(InterruptRequest request) => Write(InterruptPath, request);

    public InterruptRequest? ReadInterrupt() => Read<InterruptRequest>(InterruptPath);

    public void ClearInterrupt() => File.Delete(InterruptPath);

    public void WriteAgent(RunnerAgent agent) => Write(AgentPath, agent);

    public RunnerAgent? ReadAgent() => Read<RunnerAgent>(AgentPath);

    public void WriteSpec(AgentSpec agent) => Write(SpecPath, agent);

    public AgentSpec? ReadSpec() => Read<AgentSpec>(SpecPath);

    public void ClearSpec() => File.Delete(SpecPath);

    public void WritePermission(PendingPermission permission) => Write(PermissionPath, permission);

    public PendingPermission? ReadPermission() => Read<PendingPermission>(PermissionPath);

    public void ClearPermission() => File.Delete(PermissionPath);

    /// <summary>
    /// Appends one line to log.jsonl; when the line would take it past <see cref="LogLimitBytes"/> the file first
    /// becomes log.1.jsonl (replacing the previous one). Writers: the runner (stdout, stderr), attach and `team permit`,
    /// in several processes: log.lock orders the size check, rotation and write (PR #14 item 11); each line is a
    /// single append.
    /// </summary>
    public void AppendLog(JsonObject entry)
    {
        EnsureDirectory();
        var bytes = Encoding.UTF8.GetBytes(entry.ToJsonString(LogJson) + "\n");
        using var logLock = LockLog();
        var current = new FileInfo(LogPath);
        if (current.Exists && current.Length > 0 && current.Length + bytes.Length > LogLimitBytes)
        {
            File.Move(LogPath, RotatedLogPath, overwrite: true);
        }
        using var stream = new FileStream(LogPath, OwnerOnly(FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete));
        stream.Write(bytes);
    }

    /// <summary>A runner event: <c>{"ts","kind":"runner","event",...fields}</c>.</summary>
    public void LogEvent(string name, JsonObject? fields = null)
    {
        var entry = new JsonObject { ["ts"] = Timestamp(), ["kind"] = "runner", ["event"] = name };
        foreach (var (key, value) in fields ?? [])
        {
            entry[key] = value?.DeepClone();
        }
        AppendLog(entry);
    }

    /// <summary>One raw output line of the CLI: <c>{"ts","kind":"cli"|"cli_err","turn","line"}</c>.</summary>
    public void LogCli(int turn, string line, bool stderr) =>
        AppendLog(new JsonObject { ["ts"] = Timestamp(), ["kind"] = stderr ? "cli_err" : "cli", ["turn"] = turn, ["line"] = line });

    /// <summary>The existing log files, oldest first.</summary>
    public IReadOnlyList<string> LogFiles() => new[] { RotatedLogPath, LogPath }.Where(File.Exists).ToList();

    private string Timestamp() => Time.GetUtcNow().UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture);

    private static string ProjectFolder(string dataDirectory, string projectId)
    {
        if (!ProjectIdRegex().IsMatch(projectId ?? ""))
        {
            throw new ArgumentException($"Invalid project id for a runner folder: '{projectId}'.", nameof(projectId));
        }
        return Path.Combine(dataDirectory, RunnersFolder, projectId!);
    }

    [GeneratedRegex("^[A-Za-z0-9]{1,64}$")]
    private static partial Regex ProjectIdRegex();

    /// <summary>log.lock, retried for up to <see cref="LogLockWait"/>; null (write anyway) when another writer keeps it.</summary>
    private FileLock? LockLog()
    {
        var start = Environment.TickCount64;
        while (true)
        {
            try
            {
                return new FileLock(new FileStream(LogLockPath, OwnerOnly(FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)));
            }
            catch (IOException) when (Environment.TickCount64 - start < LogLockWait.TotalMilliseconds)
            {
                Thread.Sleep(2);
            }
            catch (IOException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// T-14 (review 10): how long taking a lock keeps trying. A status probe holds a shared lock for a moment only, so
    /// a runner that team up has just spawned must not lose its start to a team runners or team stop running then.
    /// </summary>
    internal static readonly TimeSpan ProbeGrace = TimeSpan.FromMilliseconds(200);

    private FileLock? TryLock(string path)
    {
        EnsureDirectory();
        var until = Environment.TickCount64 + (long)ProbeGrace.TotalMilliseconds;
        while (true)
        {
            try
            {
                // Unix: FileShare.None = flock(LOCK_EX | LOCK_NB).
                return new FileLock(new FileStream(path, OwnerOnly(FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)));
            }
            catch (IOException) when (Environment.TickCount64 < until)
            {
                Thread.Sleep(10);
            }
            catch (IOException)
            {
                return null;
            }
        }
    }

    /// <summary>A shared lock (flock LOCK_SH) for a moment: blocked only by a holder, never by another probe.</summary>
    private static bool IsLocked(string path)
    {
        try
        {
            using var probe = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return false;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }

    private T? Read<T>(string path) where T : class
    {
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize<T>(text, JsonOptions) ?? throw new JsonException("empty file");
        }
        catch (JsonException ex)
        {
            throw new CliException(ErrorCodes.ValidationError, $"Invalid runner file: {path} ({ex.Message}).",
                new JsonObject { ["file"] = path });
        }
    }

    /// <summary>Owner-only temporary file in the same folder, then an atomic rename over <paramref name="path"/>.</summary>
    private void Write<T>(string path, T value)
    {
        EnsureDirectory();
        var temp = Path.Combine(Directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temp, OwnerOnly(FileMode.CreateNew, FileAccess.Write, FileShare.None)))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(JsonSerializer.Serialize(value, JsonOptions) + "\n");
            }
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(temp, path, overwrite: true);
                    break;
                }
                catch (IOException) when (attempt < ReplaceAttempts)
                {
                    // Windows: a reader has the file open for a moment.
                    Thread.Sleep(10 * attempt);
                }
            }
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private static FileStreamOptions OwnerOnly(FileMode mode, FileAccess access, FileShare share)
    {
        var options = new FileStreamOptions { Mode = mode, Access = access, Share = share };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }
        return options;
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
        // Profiles as in agents.json (`readonly`); states and outcomes as in runner.md (`auth_failed`).
        options.Converters.Add(new JsonStringEnumConverter<PermissionProfile>(new LowerCaseNamingPolicy()));
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower));
        return options;
    }

    private sealed class LowerCaseNamingPolicy : JsonNamingPolicy
    {
        public override string ConvertName(string name) => name.ToLowerInvariant();
    }
}
