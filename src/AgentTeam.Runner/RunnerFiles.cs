using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using AgentTeam.Contracts;
using AgentTeam.Core.Domain;
using AgentTeam.Storage.Sqlite;

namespace AgentTeam.Runner;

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

    /// <summary>The instance's data folder this runner folder is in (`&lt;DataDirectory&gt;/runners/&lt;projectId&gt;/&lt;agent&gt;`).</summary>
    public string DataDirectory => Path.GetFullPath(Path.Combine(Directory, "..", "..", ".."));

    /// <summary>T-51: the human's own extra certificates and the server's, for the agent's CLI; only when there are both.</summary>
    public string CertificatesPath => Path.Combine(Directory, "certificates.pem");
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

    /// <summary>permission.json, or null when it is missing or unreadable (the agent can write it: never trust it to parse).</summary>
    public PendingPermission? TryReadPermission()
    {
        try
        {
            return ReadPermission();
        }
        catch (RunnerException)
        {
            return null;
        }
    }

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
        using (var stream = new FileStream(LogPath, OwnerOnly(FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)))
        {
            stream.Write(bytes);
        }
        try
        {
            LogObserver?.Invoke(entry);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // An observer (the log upload) must never break the log itself.
        }
    }

    /// <summary>
    /// Called with every entry this instance appends, after it is written (007: the runner's log upload). Only the
    /// runner process sets it; attach and `team permit` write through their own instance.
    /// </summary>
    public Action<JsonObject>? LogObserver { get; set; }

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

    // \z, not $: .NET `$` also matches before a final \n (T-22).
    [GeneratedRegex(@"^[A-Za-z0-9]{1,64}\z")]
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
            catch (UnauthorizedAccessException ex)
            {
                throw Unreadable(path, ex);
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
        catch (UnauthorizedAccessException ex)
        {
            // Architect (T-17): no access or a directory in its place is not "locked", it is a broken runner folder.
            throw Unreadable(path, ex);
        }
    }

    private static RunnerException Unreadable(string path, Exception ex) =>
        new(ErrorCodes.ValidationError, $"Unreadable runner file: {path} ({ex.Message}).", new JsonObject { ["file"] = path });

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
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // Tester (T-17): no access, a directory in its place, a read error: as invalid as bad JSON.
            throw Unreadable(path, ex);
        }
        try
        {
            return JsonSerializer.Deserialize<T>(text, JsonOptions) ?? throw new JsonException("empty file");
        }
        catch (JsonException ex)
        {
            throw new RunnerException(ErrorCodes.ValidationError, $"Invalid runner file: {path} ({ex.Message}).",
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
        // Names only: a number ("state": 99) would read as an undefined value; it is an invalid file instead.
        options.Converters.Add(new JsonStringEnumConverter<PermissionProfile>(new LowerCaseNamingPolicy(), allowIntegerValues: false));
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false));
        return options;
    }

    private sealed class LowerCaseNamingPolicy : JsonNamingPolicy
    {
        public override string ConvertName(string name) => name.ToLowerInvariant();
    }
}
