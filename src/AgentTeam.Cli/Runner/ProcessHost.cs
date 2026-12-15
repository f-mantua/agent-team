using System.ComponentModel;
using System.Diagnostics;

namespace AgentTeam.Cli.Runner;

/// <summary>
/// The real <see cref="IProcessHost"/> (specs/005 research R5). On Unix a headless turn runs in a new session
/// (`setsid`), so its whole process group can be interrupted (SIGINT) and then killed, children that outlived
/// their parent included; without `setsid` perl does the same (macOS), and with neither no turn or attach starts (PR #14
/// second review: an orphan outside its own group could not be stopped). On Windows the interrupt is skipped and the tree is killed.
/// </summary>
public sealed class ProcessHost : IProcessHost, IProcessGroupHost
{
    /// <summary>
    /// Perl's stand-in for `setsid` (macOS ships perl, not setsid; architect T-12): a new session, then exec of
    /// @ARGV = the CLI and its arguments, given as separate argv entries and never interpolated. Same pid.
    /// </summary>
    public const string PerlNewSession =
        "my $s = POSIX::setsid(); die \"setsid: $!\\n\" unless defined $s && $s != -1; exec { $ARGV[0] } @ARGV or die \"exec $ARGV[0]: $!\\n\";";

    private const string DetachedScript =
        "exec </dev/null >/dev/null 2>&1; if command -v setsid >/dev/null 2>&1; then exec setsid \"$@\"; else trap '' HUP; exec \"$@\"; fi";

    /// <summary>How long an interrupted turn may take to end before its tree is killed.</summary>
    public TimeSpan InterruptGrace { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>How long what a finished turn left in its group has between SIGTERM and SIGKILL (T-14).</summary>
    public TimeSpan TermGrace { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How often the group is counted while it ends: /proc on Linux is cheap, a ps run elsewhere is not.</summary>
    public TimeSpan GroupPoll { get; init; } = OperatingSystem.IsLinux() ? TimeSpan.FromMilliseconds(50) : TimeSpan.FromMilliseconds(250);

    /// <summary>Live processes in a process group (tests replace it).</summary>
    public Func<int, int> CountGroup { get; init; } = GroupMembers;

    /// <summary>Sends a signal to a process group (tests replace it).</summary>
    public Func<string, int, bool> SignalGroup { get; init; } = (signal, group) => Signal(signal, group, group: true);

    /// <summary>How long to keep reading the output after the CLI exited (a background child may hold the pipe).</summary>
    public TimeSpan OutputDrain { get; init; } = TimeSpan.FromSeconds(2);

    public Task<ProcessResult> RunAsync(CliInvocation invocation, Action<string> onStdout, Action<string> onStderr, CancellationToken ct) =>
        RunAsync(invocation, _ => { }, onStdout, onStderr, ct);

    public async Task<ProcessResult> RunAsync(CliInvocation invocation, Action<CliProcess> onStarted, Action<string> onStdout,
        Action<string> onStderr, CancellationToken ct)
    {
        var isolation = RequireIsolation(invocation);
        var info = StartInfo(invocation, isolation is null ? null : Prefix(isolation));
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
        RequireIsolation(invocation);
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
        using var process = Start(StartInfo(invocation, OperatingSystem.IsWindows() ? null : ["/bin/sh", "-c", DetachedScript, "sh"]), invocation);
        return process.Id;
    }

    /// <summary>`setsid` (preferred) or `perl` on <paramref name="path"/>, or null when neither is there.</summary>
    public static ProcessIsolation? FindIsolation(string? path) =>
        ExecutableLocator.Find("setsid", path) is { } setsid ? new ProcessIsolation("setsid", setsid)
        : ExecutableLocator.Find("perl", path) is { } perl ? new ProcessIsolation("perl", perl)
        : null;

    /// <summary>The command line that runs <paramref name="fileName"/> with <paramref name="arguments"/> in a new session.</summary>
    public static string[] IsolatedArgv(ProcessIsolation isolation, string fileName, IReadOnlyList<string> arguments) =>
        [.. Prefix(isolation), fileName, .. arguments];

    private static string[] Prefix(ProcessIsolation isolation) =>
        isolation.Tool == "perl" ? [isolation.Path, "-MPOSIX", "-e", PerlNewSession, "--"] : [isolation.Path];

    /// <summary>
    /// Unix: setsid or perl must be on the PATH the CLI gets (its own, else this process's); with neither, refused
    /// (no unisolated fallback). Null on Windows.
    /// </summary>
    private static ProcessIsolation? RequireIsolation(CliInvocation invocation)
    {
        if (OperatingSystem.IsWindows())
        {
            return null;
        }
        var path = invocation.Environment.TryGetValue("PATH", out var own) ? own : Environment.GetEnvironmentVariable("PATH");
        return FindIsolation(path) ?? throw new CliException(Contracts.ErrorCodes.ValidationError,
            "no process isolation: neither setsid nor perl is on PATH; agent turns and attach need one to run the CLI in its own process group (install util-linux or perl).");
    }

    /// <summary>The invocation, or <paramref name="prefix"/> (a program and its first arguments) running it.</summary>
    private static ProcessStartInfo StartInfo(CliInvocation invocation, IReadOnlyList<string>? prefix, bool interactive = false)
    {
        ProcessStartInfo info;
        if (prefix is null)
        {
            info = new ProcessStartInfo(invocation.FileName);
        }
        else
        {
            info = new ProcessStartInfo(prefix[0]);
            foreach (var arg in prefix.Skip(1))
            {
                info.ArgumentList.Add(arg);
            }
            info.ArgumentList.Add(invocation.FileName);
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

    public async Task<int> EndGroupAsync(CliProcess process, CancellationToken ct)
    {
        if (OperatingSystem.IsWindows())
        {
            return 0;
        }
        // The CLI (the group leader) has exited and been reaped: whatever is in its group was started by the turn.
        // pr-t14 review 1: a group seen empty may get its id reused, so membership is checked right before each signal
        // and nothing is sent after it was seen empty.
        var left = CountGroup(process.Id);
        if (left == 0 || CountGroup(process.Id) == 0)
        {
            return 0; // nothing left, or it ended by itself: nothing killed
        }
        SignalGroup("TERM", process.Id);
        var start = Environment.TickCount64;
        while (true)
        {
            if (CountGroup(process.Id) == 0)
            {
                return left;
            }
            if (Environment.TickCount64 - start >= TermGrace.TotalMilliseconds)
            {
                break;
            }
            await Task.Delay(GroupPoll, ct);
        }
        // The count just above was not empty: the KILL follows it directly.
        SignalGroup("KILL", process.Id);
        return left;
    }

    /// <summary>Live (not zombie) processes in process group <paramref name="group"/>: /proc on Linux, ps elsewhere.</summary>
    private static int GroupMembers(int group)
    {
        if (OperatingSystem.IsLinux())
        {
            var count = 0;
            foreach (var dir in Directory.EnumerateDirectories("/proc"))
            {
                if (!int.TryParse(Path.GetFileName(dir), out _))
                {
                    continue;
                }
                try
                {
                    // pid (comm) state ppid pgrp ...: comm may hold spaces and parentheses, so split after the last ')'.
                    var stat = File.ReadAllText(Path.Combine(dir, "stat"));
                    var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
                    if (fields[0] != "Z" && int.Parse(fields[2], System.Globalization.CultureInfo.InvariantCulture) == group)
                    {
                        count++;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or IndexOutOfRangeException)
                {
                    // Gone meanwhile, or not readable.
                }
            }
            return count;
        }
        var info = new ProcessStartInfo("ps") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in (string[])["-A", "-o", "pgid=", "-o", "stat="])
        {
            info.ArgumentList.Add(arg);
        }
        try
        {
            using var ps = Process.Start(info);
            if (ps is null)
            {
                return 0;
            }
            var output = ps.StandardOutput.ReadToEnd();
            ps.WaitForExit(5000);
            return output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                .Count(f => f.Length >= 2 && f[0] == group.ToString(System.Globalization.CultureInfo.InvariantCulture) && !f[1].StartsWith('Z'));
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return 0;
        }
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

/// <summary>How a turn's CLI gets its own session and process group on Unix: <c>setsid</c> or <c>perl</c>, at <c>Path</c>.</summary>
public sealed record ProcessIsolation(string Tool, string Path);
