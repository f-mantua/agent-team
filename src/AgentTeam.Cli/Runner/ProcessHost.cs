using System.ComponentModel;
using System.Diagnostics;

namespace AgentTeam.Cli.Runner;

/// <summary>
/// The real <see cref="IProcessHost"/> (specs/005 research R5). On Unix a headless turn runs in a new session
/// (`setsid`), so its whole process group can be interrupted (SIGINT) and then killed, children that outlived
/// their parent included; without `setsid` no turn or attach starts (PR #14 second review: an orphan outside its own
/// group could not be stopped). On Windows the interrupt is skipped and the tree is killed.
/// </summary>
public sealed class ProcessHost : IProcessHost, IProcessGroupHost
{
    /// <summary>
    /// Unix: runs "$@" in a new session (setsid execs in place: same pid) with stdio as given. The command is never
    /// part of the script: it is passed as positional parameters.
    /// </summary>
    private const string NewSessionScript = "exec setsid \"$@\"";

    private const string DetachedScript =
        "exec </dev/null >/dev/null 2>&1; if command -v setsid >/dev/null 2>&1; then exec setsid \"$@\"; else trap '' HUP; exec \"$@\"; fi";

    /// <summary>How long an interrupted turn may take to end before its tree is killed.</summary>
    public TimeSpan InterruptGrace { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>How long to keep reading the output after the CLI exited (a background child may hold the pipe).</summary>
    public TimeSpan OutputDrain { get; init; } = TimeSpan.FromSeconds(2);

    public Task<ProcessResult> RunAsync(CliInvocation invocation, Action<string> onStdout, Action<string> onStderr, CancellationToken ct) =>
        RunAsync(invocation, _ => { }, onStdout, onStderr, ct);

    public async Task<ProcessResult> RunAsync(CliInvocation invocation, Action<CliProcess> onStarted, Action<string> onStdout,
        Action<string> onStderr, CancellationToken ct)
    {
        RequireSetsid(invocation);
        var info = StartInfo(invocation, OperatingSystem.IsWindows() ? null : NewSessionScript);
        info.RedirectStandardInput = true;
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        info.StandardOutputEncoding = System.Text.Encoding.UTF8;
        info.StandardErrorEncoding = System.Text.Encoding.UTF8;

        using var process = Start(info, invocation);
        onStarted(new CliProcess(process.Id, StartTime(process) ?? DateTimeOffset.UtcNow));
        process.StandardInput.Close();
        var stdout = PumpAsync(process.StandardOutput, onStdout);
        var stderr = PumpAsync(process.StandardError, onStderr);
        var groupLeader = !OperatingSystem.IsWindows();

        var canceled = false;
        try
        {
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            canceled = true;
            if (groupLeader)
            {
                Signal("INT", process.Id, group: true);
            }
            if (!groupLeader || !await ExitsWithinAsync(process, InterruptGrace))
            {
                KillTree(process, groupLeader);
            }
            await process.WaitForExitAsync(CancellationToken.None);
        }
        if (canceled && groupLeader)
        {
            // Children that survived the interrupt are still in the CLI's process group.
            Signal("KILL", process.Id, group: true);
        }

        await Task.WhenAny(Task.WhenAll(stdout, stderr), Task.Delay(OutputDrain, CancellationToken.None));
        return new ProcessResult(process.ExitCode, canceled);
    }

    public async Task<int> RunInteractiveAsync(CliInvocation invocation, CancellationToken ct)
    {
        // Attached to this console: same session and terminal, no redirection. Refused without setsid like a turn:
        // the sessions it shares with the runner must be stoppable as groups.
        RequireSetsid(invocation);
        using var process = Start(StartInfo(invocation, null, interactive: true), invocation);
        try
        {
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            KillTree(process, group: false);
            await process.WaitForExitAsync(CancellationToken.None);
        }
        return process.ExitCode;
    }

    public int StartDetached(CliInvocation invocation)
    {
        // Windows: no console window; the process outlives this one (no job object ties them).
        using var process = Start(StartInfo(invocation, OperatingSystem.IsWindows() ? null : DetachedScript), invocation);
        return process.Id;
    }

    /// <summary>Unix: `setsid` must be on the PATH the CLI gets (its own, else this process's); no fallback.</summary>
    private static void RequireSetsid(CliInvocation invocation)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        var path = invocation.Environment.TryGetValue("PATH", out var own) ? own : Environment.GetEnvironmentVariable("PATH");
        if (ExecutableLocator.Find("setsid", path) is null)
        {
            throw new CliException(Contracts.ErrorCodes.ValidationError,
                "setsid not found: agent turns and attach need it to run the CLI in its own process group (install util-linux).");
        }
    }

    /// <summary>The invocation, or (Unix) `sh -c &lt;script&gt; sh &lt;file&gt; &lt;args…&gt;` running it.</summary>
    private static ProcessStartInfo StartInfo(CliInvocation invocation, string? unixScript, bool interactive = false)
    {
        ProcessStartInfo info;
        if (unixScript is null)
        {
            info = new ProcessStartInfo(invocation.FileName);
        }
        else
        {
            info = new ProcessStartInfo("/bin/sh");
            foreach (var arg in (string[])["-c", unixScript, "sh", invocation.FileName])
            {
                info.ArgumentList.Add(arg);
            }
        }
        foreach (var arg in invocation.Arguments)
        {
            info.ArgumentList.Add(arg);
        }
        info.UseShellExecute = false;
        info.CreateNoWindow = !interactive;
        info.WorkingDirectory = invocation.WorkingDirectory;
        foreach (var (key, value) in invocation.Environment)
        {
            info.Environment[key] = value;
        }
        return info;
    }

    private static Process Start(ProcessStartInfo info, CliInvocation invocation)
    {
        try
        {
            return Process.Start(info) ?? throw new InvalidOperationException("no process started");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            throw new CliException(Contracts.ErrorCodes.ValidationError, $"Cannot start {invocation.FileName}: {ex.Message}");
        }
    }

    private static async Task PumpAsync(StreamReader reader, Action<string> onLine)
    {
        try
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                onLine(line);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
        }
    }

    private static async Task<bool> ExitsWithinAsync(Process process, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            await process.WaitForExitAsync(cts.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private static void KillTree(Process process, bool group)
    {
        if (group)
        {
            Signal("KILL", process.Id, group: true);
        }
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // Already gone.
        }
    }

    public bool IsAlive(CliProcess process)
    {
        var leader = Find(process.Id);
        try
        {
            // The leader under that id must be the same process (same start time, to the second); on Unix a group
            // whose leader exited is still ours (an id in use as a group id is not given to a new process).
            if (leader is not null)
            {
                return StartTime(leader) is { } started && (started - process.StartedAt).Duration() < TimeSpan.FromSeconds(1)
                    && !leader.HasExited;
            }
            return !OperatingSystem.IsWindows() && Signal("0", process.Id, group: true);
        }
        finally
        {
            leader?.Dispose();
        }
    }

    public async Task KillAsync(CliProcess process, CancellationToken ct)
    {
        if (OperatingSystem.IsWindows())
        {
            using var leader = Find(process.Id);
            if (leader is not null)
            {
                KillTree(leader, group: false);
            }
            return;
        }
        Signal("INT", process.Id, group: true);
        var start = Environment.TickCount64;
        while (Signal("0", process.Id, group: true) && Environment.TickCount64 - start < InterruptGrace.TotalMilliseconds)
        {
            await Task.Delay(100, ct);
        }
        Signal("KILL", process.Id, group: true);
    }

    private static Process? Find(int id)
    {
        try
        {
            return Process.GetProcessById(id);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static DateTimeOffset? StartTime(Process process)
    {
        try
        {
            return new DateTimeOffset(process.StartTime);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>`kill -&lt;signal&gt; [--] -pgid` (or pid): no P/Invoke, Unix only; true when kill succeeded.</summary>
    private static bool Signal(string signal, int pid, bool group)
    {
        var info = new ProcessStartInfo("kill") { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
        info.ArgumentList.Add($"-{signal}");
        info.ArgumentList.Add("--");
        info.ArgumentList.Add(group ? $"-{pid}" : $"{pid}");
        try
        {
            using var kill = Process.Start(info);
            if (kill is null || !kill.WaitForExit(5000))
            {
                return false;
            }
            return kill.ExitCode == 0;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }
}
