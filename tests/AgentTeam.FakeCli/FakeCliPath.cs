using System.Text.Json;

namespace AgentTeam.FakeCli;

/// <summary>
/// Puts the fake CLI on a temporary PATH as `claude` / `copilot`: a `sh` shim (Unix) or a `.cmd` shim
/// (Windows) per CLI that runs this assembly with `--fake-as &lt;cli&gt;`. Pass <see cref="Environment"/> to
/// the process under test (it never touches this process's environment). The folder is deleted on Dispose.
/// </summary>
public sealed class FakeCliPath : IDisposable
{
    /// <summary>When set, a Unix shim exits 0 at once without starting the fake (T-32: proves the shim can be executed).</summary>
    public const string ShimProbeVariable = "FAKE_CLI_SHIM_PROBE";

    private readonly string root;

    private FakeCliPath(string root, IReadOnlyList<string> clis)
    {
        this.root = root;
        Directory = System.IO.Directory.CreateDirectory(Path.Combine(root, "bin")).FullName;
        LogFile = Path.Combine(root, "fake-cli.jsonl");
        var inherited = System.Environment.GetEnvironmentVariable("PATH");
        PathVariable = string.IsNullOrEmpty(inherited) ? Directory : Directory + Path.PathSeparator + inherited;
        Environment = new Dictionary<string, string>
        {
            ["PATH"] = PathVariable,
            ["FAKE_CLI_LOG"] = LogFile,
        };
        foreach (var cli in clis)
        {
            WriteShim(cli);
        }
    }

    /// <summary>Folder on PATH holding the shims.</summary>
    public string Directory { get; }

    /// <summary>JSONL file every invocation is recorded to (FAKE_CLI_LOG).</summary>
    public string LogFile { get; }

    /// <summary>The shim folder followed by this process's PATH.</summary>
    public string PathVariable { get; }

    /// <summary>Variables to give the process under test: PATH and FAKE_CLI_LOG.</summary>
    public IReadOnlyDictionary<string, string> Environment { get; }

    /// <summary>A new temporary folder with shims for <paramref name="clis"/> (default: claude and copilot).</summary>
    public static FakeCliPath Create(params string[] clis)
    {
        var root = System.IO.Directory.CreateTempSubdirectory("agent-team-fakecli-").FullName;
        return new FakeCliPath(root, clis.Length == 0 ? FakeCliApp.Personas : clis);
    }

    /// <summary>Full path of the shim for <paramref name="cli"/>.</summary>
    public string ExecutablePath(string cli) => Path.Combine(Directory, OperatingSystem.IsWindows() ? cli + ".cmd" : cli);

    /// <summary>The records written so far (empty when nothing ran).</summary>
    public IReadOnlyList<FakeCliRecord> ReadLog()
    {
        if (!File.Exists(LogFile))
        {
            return [];
        }

        var text = ReadAllText();

        // Only complete records: a fake may be writing the last line right now.
        var complete = text[..(text.LastIndexOf('\n') + 1)];
        return complete.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonSerializer.Deserialize<FakeCliRecord>(line, FakeCliRecord.Json)!)
            .ToList();
    }

    /// <summary>The fakes write under an exclusive lock (see FakeCliApp's Log): wait for it briefly.</summary>
    private string ReadAllText()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(LogFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }
            catch (IOException) when (attempt < 1000)
            {
                Thread.Sleep(5);
            }
        }
    }

    public void Dispose()
    {
        try
        {
            System.IO.Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private void WriteShim(string cli)
    {
        if (!FakeCliApp.Personas.Contains(cli))
        {
            throw new ArgumentException($"unknown fake CLI '{cli}' (known: {string.Join(", ", FakeCliApp.Personas)})", nameof(cli));
        }

        var (program, prefix) = Launcher();
        var path = ExecutablePath(cli);
        if (OperatingSystem.IsWindows())
        {
            var head = prefix is null ? $"\"{program}\"" : $"\"{program}\" \"{prefix}\"";
            File.WriteAllText(path, $"@{head} --fake-as {cli} %*\r\n");
        }
        else
        {
            var head = prefix is null ? Quote(program) : Quote(program) + " " + Quote(prefix);
            WriteScript(path, $"exec {head} --fake-as {cli} \"$@\"\n");
        }
    }

    /// <summary>Unix: writes an executable `sh` script that can be started at once.</summary>
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    internal static void WriteScript(string path, string body)
    {
        File.WriteAllText(path, $"#!/bin/sh\n[ -n \"${ShimProbeVariable}\" ] && exit 0\n{body}");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        WaitUntilExecutable(path);
    }

    /// <summary>
    /// T-32: a thread that starts a process (fork) while the shim's write handle is open keeps that handle until its child
    /// execs, and executing the shim then fails with ETXTBSY ('Text file busy'). Executing it once here, retrying while
    /// that error lasts, guarantees no stray write handle is left: later starts of the shim cannot hit it.
    /// </summary>
    private static void WaitUntilExecutable(string path)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        for (;;)
        {
            try
            {
                var info = new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = false };
                info.Environment[ShimProbeVariable] = "1";
                using var probe = System.Diagnostics.Process.Start(info)!;
                probe.WaitForExit();
                return;
            }
            catch (System.ComponentModel.Win32Exception) when (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(5);
            }
        }
    }

    /// <summary>The app host next to this assembly when present, otherwise `dotnet &lt;dll&gt;`.</summary>
    private static (string Program, string? Prefix) Launcher()
    {
        var dll = typeof(FakeCliPath).Assembly.Location;
        var host = Path.ChangeExtension(dll, OperatingSystem.IsWindows() ? ".exe" : null);
        if (File.Exists(host))
        {
            return (host, null);
        }

        var dotnet = System.Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        return (string.IsNullOrEmpty(dotnet) ? "dotnet" : dotnet, dll);
    }

    internal static string Quote(string value) => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
}

/// <summary>One line of the FAKE_CLI_LOG file.</summary>
public sealed record FakeCliRecord
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>`start`, `exec`, `input`, `sigint`, `sigterm` or `exit`.</summary>
    public string Event { get; init; } = "";

    /// <summary>`claude` or `copilot`.</summary>
    public string Cli { get; init; } = "";

    /// <summary>Arguments as received (without `--fake-as`); on `start` only.</summary>
    public IReadOnlyList<string> Argv { get; init; } = [];

    public string Cwd { get; init; } = "";

    /// <summary>Selected variables (null when unset); on `start` only.</summary>
    public IReadOnlyDictionary<string, string?> Env { get; init; } = new Dictionary<string, string?>();

    public int Pid { get; init; }
    public DateTimeOffset Time { get; init; }

    /// <summary>On `exit` and on a waited `exec`.</summary>
    public int? ExitCode { get; init; }

    /// <summary>On a waited `exec`; on `input`, the line read.</summary>
    public string? Stdout { get; init; }

    public string? Stderr { get; init; }

    /// <summary>On `exec`: the command after expansion.</summary>
    public IReadOnlyList<string>? ExecArgv { get; init; }

    /// <summary>On `exec`: pid of the child (useful to check it is gone after a tree kill).</summary>
    public int? ExecPid { get; init; }
}
