namespace AgentTeam.Cli.Runner;

/// <summary>Finds a CLI on PATH (with PATHEXT on Windows) and reads its `--version` (team doctor, run-agent).</summary>
public static class ExecutableLocator
{
    private const string DefaultPathExt = ".COM;.EXE;.BAT;.CMD";

    /// <summary>
    /// Full path of <paramref name="name"/> in the folders of <paramref name="pathVariable"/>, in order; null when absent.
    /// Unix: a regular file with an execute bit. Windows: <paramref name="name"/> plus each PATHEXT extension.
    /// </summary>
    public static string? Find(string name, string? pathVariable, string? pathExt = null, bool? windows = null)
    {
        if (string.IsNullOrEmpty(pathVariable))
        {
            return null;
        }
        var onWindows = windows ?? OperatingSystem.IsWindows();
        var separator = onWindows ? ';' : Path.PathSeparator;
        var extensions = onWindows
            ? (string.IsNullOrEmpty(pathExt) ? DefaultPathExt : pathExt).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : [""];
        foreach (var folder in pathVariable.Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            foreach (var extension in extensions)
            {
                var candidate = Path.Combine(folder.Trim('"'), name + extension);
                if (IsExecutable(candidate, onWindows))
                {
                    return candidate;
                }
            }
        }
        return null;
    }

    /// <summary>
    /// Why <paramref name="path"/> cannot be run, or null: a Windows batch launcher (.cmd/.bat, e.g. npm's shims) would
    /// have to go through cmd.exe, whose quoting rules make the arguments injectable (PR #14 second review). Checked by
    /// doctor, up, run-agent and attach before anything runs it.
    /// </summary>
    public static string? BatchLauncherProblem(string path) =>
        Path.GetExtension(path).ToUpperInvariant() is ".CMD" or ".BAT"
            ? $"batch launcher {path} is not supported; install the native executable"
            : null;

    /// <summary>The first line of `&lt;executable&gt; --version`, or null when it cannot be run, fails or times out.</summary>
    public static async Task<string?> ReadVersionAsync(string executable, IReadOnlyDictionary<string, string> environment, TimeSpan timeout,
        CancellationToken ct)
    {
        var result = await ProgramOutput.ReadAsync(executable, ["--version"], environment, timeout, ct);
        return result is { ExitCode: 0 }
            ? result.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault()
            : null;
    }

    private static bool IsExecutable(string path, bool windows)
    {
        if (!File.Exists(path))
        {
            return false;
        }
        if (windows || OperatingSystem.IsWindows())
        {
            return true;
        }
        const UnixFileMode Execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        return (File.GetUnixFileMode(path) & Execute) != 0;
    }
}
