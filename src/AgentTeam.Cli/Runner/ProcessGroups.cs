using System.Text.Json.Nodes;

namespace AgentTeam.Cli.Runner;

/// <summary>
/// A turn's CLI process (Unix: the leader of its own process group) and when it started: the start time tells it apart
/// from a later process that got the same id.
/// </summary>
public sealed record CliProcess(int Id, DateTimeOffset StartedAt);

/// <summary>
/// PR #14 item 4: a runner killed during a turn releases session.lock while its CLI keeps working on the session. The
/// runner records the CLI process in state.json; a new runner (at start) and `team attach` (before taking the lock)
/// stop it if it is still alive. Kept apart from <see cref="IProcessHost"/> (Runner/Contracts.cs is fixed).
/// </summary>
public interface IProcessGroupHost
{
    /// <summary>As <see cref="IProcessHost.RunAsync"/>, calling <paramref name="onStarted"/> once the CLI process exists.</summary>
    Task<ProcessResult> RunAsync(CliInvocation invocation, Action<CliProcess> onStarted, Action<string> onStdout, Action<string> onStderr,
        CancellationToken ct);

    /// <summary>True while that CLI (Unix: its process group) still runs; false for another process with the same id.</summary>
    bool IsAlive(CliProcess process);

    /// <summary>Interrupt, then kill after the grace period: Unix the whole process group, Windows the process tree.</summary>
    Task KillAsync(CliProcess process, CancellationToken ct);

    /// <summary>
    /// T-14 (review 11): after a turn that ended by itself, terminates what is left in its process group (SIGTERM, then
    /// SIGKILL after the grace) and returns how many processes were left; 0 on Windows (no group to find).
    /// </summary>
    Task<int> EndGroupAsync(CliProcess process, CancellationToken ct);
}

public static class OrphanCli
{
    /// <summary>
    /// Logs `orphan_cli_killed` {pid} and stops <paramref name="process"/> when it is still alive; true when it did.
    /// The caller has made sure no live runner owns it.
    /// </summary>
    public static async Task<bool> StopAsync(IProcessHost host, RunnerFiles files, CliProcess? process, CancellationToken ct)
    {
        if (process is null || host is not IProcessGroupHost groups || !groups.IsAlive(process))
        {
            return false;
        }
        // Logged first: whoever watches the CLI die finds the event already written.
        files.LogEvent("orphan_cli_killed", new JsonObject { ["pid"] = process.Id });
        await groups.KillAsync(process, ct);
        return true;
    }
}
