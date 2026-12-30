using System.Diagnostics;

namespace AgentTeam.Cli.Runner;

/// <summary>What a program that ended printed, and its exit code.</summary>
public sealed record ProgramResult(int ExitCode, string Out, string Error);

/// <summary>Runs a short program without a shell and without input, and reads all it prints.</summary>
internal static class ProgramOutput
{
    /// <summary>Null when it cannot be started or does not end in time.</summary>
    /// <param name="environment">Added to this process's variables.</param>
    public static async Task<ProgramResult?> ReadAsync(string executable, IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string> environment, TimeSpan timeout, CancellationToken ct)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }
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
                // Both pipes are read at once: a program that writes a lot to stderr must not block on a full pipe.
                var error = process.StandardError.ReadToEndAsync(cts.Token);
                var output = await process.StandardOutput.ReadToEndAsync(cts.Token);
                var errorText = await error;
                await process.WaitForExitAsync(cts.Token);
                return new ProgramResult(process.ExitCode, output, errorText);
            }
            catch (OperationCanceledException)
            {
                // Timeout or the caller's cancellation alike: kill the program and reap it (Dispose alone leaves it
                // running, PR #14), then report the timeout as unreadable and let the caller's cancellation through.
                await KillAsync(process);
                ct.ThrowIfCancellationRequested();
                return null;
            }
        }
    }

    private static async Task KillAsync(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
        }
        using var reap = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await process.WaitForExitAsync(reap.Token);
        }
        catch (OperationCanceledException)
        {
        }
    }
}
