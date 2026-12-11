using AgentTeam.Cli.Runner;

namespace AgentTeam.Cli.Commands;

/// <summary>
/// `team attach` (specs/005 FR-017): takes the agent's session lock (waiting for the current turn, or asking the runner
/// to interrupt it), runs the CLI interactively on the agent's session, and releases the lock when the CLI exits.
/// </summary>
/// <param name="invocation">The adapter's attach invocation with the runner environment (built once the lock is held).</param>
/// <param name="requestInterrupt">Asks the runner to interrupt the current turn (the `interrupt` file).</param>
/// <param name="say">One line for the person attaching.</param>
public sealed class AttachSession(
    RunnerFiles files,
    IProcessHost host,
    Func<CliInvocation> invocation,
    Action requestInterrupt,
    Action<string> say,
    TimeProvider time,
    TimeSpan poll)
{
    public const string Waiting = "waiting for the current turn…";
    public const string Interrupting = "interrupting the current turn…";

    /// <summary>The CLI's exit code.</summary>
    public async Task<int> RunAsync(bool now, CancellationToken ct)
    {
        var sessionLock = files.TryLockSession();
        if (sessionLock is null)
        {
            if (now)
            {
                requestInterrupt();
                say(Interrupting);
            }
            else
            {
                say(Waiting);
            }
            files.LogEvent("attach_wait");
            sessionLock = await files.WaitSessionLockAsync(poll, time, ct);
        }
        using (sessionLock)
        {
            files.LogEvent("attached");
            try
            {
                return await host.RunInteractiveAsync(invocation(), ct);
            }
            finally
            {
                files.LogEvent("detached");
            }
        }
    }
}
