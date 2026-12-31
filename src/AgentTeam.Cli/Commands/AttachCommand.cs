using System.CommandLine;
using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;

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
        // A dead runner released session.lock, but the CLI of its last turn may still work on the session (PR #14).
        if (!files.IsRunnerLocked())
        {
            await OrphanCli.StopAsync(host, files, files.ReadState()?.CliProcess, ct);
        }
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
                var cli = invocation();
                say($"Attached to {files.Agent}. Messages and directives queue until you exit this CLI. The runner resumes automatically.");
                return await host.RunInteractiveAsync(cli, ct);
            }
            finally
            {
                try { files.RecordDetach(time.GetUtcNow()); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    TryLog("detach_record_failed");
                }
                TryLog("detached");
            }
        }
    }

    // A full or unwritable runner directory can also prevent logging the timestamp failure.
    void TryLog(string name)
    {
        try { files.LogEvent(name); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>`team attach &lt;name&gt; [--now]`: the human enters the agent's session (FR-017); exit code of the CLI.</summary>
public static class AttachCommand
{
    public static Command Build(CommandFactory f)
    {
        var name = new Argument<string>("name") { Description = "Agent whose session to open" };
        var now = new Option<bool>("--now") { Description = "Interrupt the turn in progress instead of waiting for it" };
        var command = f.Create("attach", "Open an agent's CLI session interactively (waits for the current turn, or interrupts it with --now)",
            async (ctx, ct) =>
            {
                ctx.RefuseInsideAgentSession("attach", "only the human opens an agent's session");
                var agentName = ctx.Parse.GetValue(name)!;
                var team = TeamExecutable.Require(ctx.Env);
                var project = await ctx.ResolveProjectAsync(ct);
                RunnerFiles files;
                try
                {
                    files = RunnerFiles.For(ctx.Env.DataDirectory, project.Id, agentName, ctx.Env.Time);
                }
                catch (ArgumentException ex)
                {
                    throw new CliException(ErrorCodes.ValidationError, ex.Message, new() { ["field"] = "name" });
                }
                // The runner's own copy of the agent (agent.json) and session (state.json): same flags as its turns.
                if (files.ReadAgent() is not { } runnerAgent || files.ReadState() is not { } state)
                {
                    throw new CliException(ErrorCodes.AgentNotFound, NoRunner(agentName, project.Name), new() { ["agent"] = agentName });
                }
                if (!state.SessionCreated)
                {
                    throw new CliException(ErrorCodes.ValidationError, NoSession(agentName), new() { ["field"] = "name" });
                }
                var adapter = Adapters.Find(runnerAgent.Agent.Cli)
                    ?? throw new CliException(ErrorCodes.ValidationError, $"Unknown CLI '{runnerAgent.Agent.Cli}'.", new() { ["field"] = "cli" });
                var cliPath = ExecutableLocator.Find(adapter.ExecutableName, ctx.Env.Variable("PATH"), ctx.Env.Variable("PATHEXT"))
                    ?? throw new CliException(ErrorCodes.ValidationError,
                        $"'{adapter.ExecutableName}' is not on PATH. Run `team doctor` to check the CLIs.", new() { ["field"] = "cli" });
                if (ExecutableLocator.BatchLauncherProblem(cliPath) is { } batch)
                {
                    throw new CliException(ErrorCodes.ValidationError, $"{batch}.", new() { ["field"] = "cli" });
                }

                var session = new AttachSession(files, ctx.Env.Processes,
                    () => RunnerEnvironment.Apply(adapter.BuildAttach(new TurnRequest
                    {
                        Agent = runnerAgent.Agent,
                        // Read again once the lock is held: the turn we waited for may have stored the session.
                        SessionId = files.ReadState()?.SessionId ?? state.SessionId,
                        CreateSession = false,
                        TeamExecutable = team,
                        CliExecutable = cliPath,
                    }), files, runnerAgent),
                    () => files.RequestInterrupt(new InterruptRequest("attach", ctx.Env.Time.GetUtcNow())),
                    ctx.Printer.Line, ctx.Env.Time, ctx.Env.PollInterval);
                return await session.RunAsync(ctx.Parse.GetValue(now), ct);
            });
        command.Add(name);
        command.Add(now);
        return command;
    }

    /// <summary>Why there is nothing to attach to: no runner files (also shown by the console, 006).</summary>
    public static string NoRunner(string agent, string projectName) =>
        $"No runner for '{agent}' in project '{projectName}': start one with `team up {agent}`.";

    /// <summary>Why there is nothing to attach to yet: no session (also shown by the console, 006).</summary>
    public static string NoSession(string agent) =>
        $"'{agent}' has no session yet: send {agent} a message and let its first turn run, then attach.";
}
