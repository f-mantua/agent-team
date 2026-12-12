using System.Diagnostics;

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
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        info.ArgumentList.Add("--version");
        foreach (var (key, value) in environment)
        {
            info.Environment[key] = value;
        }
        Process? process;
        try
        {
            process = Process.Start(info);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
        if (process is null)
        {
            return null;
        }
        using (process)
        using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            cts.CancelAfter(timeout);
            process.StandardInput.Close();
            try
            {
                // Both pipes are read at once: a CLI that writes a lot to stderr must not block on a full pipe.
                var stderr = process.StandardError.ReadToEndAsync(cts.Token);
                var output = await process.StandardOutput.ReadToEndAsync(cts.Token);
                await stderr;
                await process.WaitForExitAsync(cts.Token);
                var line = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
                return process.ExitCode == 0 ? line : null;
            }
            catch (OperationCanceledException)
            {
                // Timeout or the caller's cancellation alike: kill the probe and reap it (Dispose alone leaves it
                // running, PR #14), then report the timeout as unreadable and let the caller's cancellation through.
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                }
                using (var reap = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
                {
                    try
                    {
                        await process.WaitForExitAsync(reap.Token);
                    }
                    catch (OperationCanceledException)
                    {
                    }
                }
                ct.ThrowIfCancellationRequested();
                return null;
            }
        }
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
