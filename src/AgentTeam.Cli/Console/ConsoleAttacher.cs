using AgentTeam.Cli.Commands;
using AgentTeam.Cli.Config;
using AgentTeam.Runner;

namespace AgentTeam.Cli.Console;

/// <summary>Attaching to an agent from the console (research R2): checked inside the console, run on the plain terminal.</summary>
public interface IConsoleAttacher
{
    /// <summary>Why the agent cannot be attached to (no runner, no session): shown in the console, nothing torn down.</summary>
    string? Refusal(KnownProject project, string agent);

    /// <summary>True when a turn is running: the console asks whether to interrupt it first.</summary>
    bool TurnRunning(KnownProject project, string agent);

    /// <summary>Runs the attach with the terminal (the console is gone meanwhile); the CLI's exit code.</summary>
    int Run(KnownProject project, string agent, bool now);
}

/// <summary>
/// The real attacher: `team attach &lt;agent&gt; [--now]` run in-process in the project folder, as human, with the
/// process's console, so the rules and messages are the command's own (FR-007).
/// </summary>
public sealed class ConsoleAttacher(CliEnvironment env) : IConsoleAttacher
{
    private static readonly string[] SessionVariables =
        [CliEnvironment.AgentVariable, Identity.RunnerVariable, CliEnvironment.ProjectVariable, CliEnvironment.ServerVariable];

    public string? Refusal(KnownProject project, string agent)
    {
        try
        {
            var files = RunnerFiles.For(env.DataDirectory, project.ProjectId, agent);
            return files.ReadAgent() is null || files.ReadState() is not { } state ? AttachCommand.NoRunner(agent, project.Name)
                : !state.SessionCreated ? AttachCommand.NoSession(agent)
                : null;
        }
        catch (Exception ex) when (ex is RunnerException or ArgumentException)
        {
            return ex.Message;
        }
    }

    public bool TurnRunning(KnownProject project, string agent)
    {
        try
        {
            return RunnerFiles.For(env.DataDirectory, project.ProjectId, agent).ReadState()?.State == RunnerStatus.Running;
        }
        catch (Exception ex) when (ex is RunnerException or ArgumentException)
        {
            return false;
        }
    }

    public int Run(KnownProject project, string agent, bool now)
    {
        var variables = env.Variables.Where(v => !SessionVariables.Contains(v.Key, StringComparer.Ordinal))
            .ToDictionary(v => v.Key, v => v.Value, StringComparer.Ordinal);
        var attachEnv = env with
        {
            CurrentDirectory = project.Folder,
            Variables = variables,
            Out = System.Console.Out,
            Error = System.Console.Error,
        };
        string[] args = now ? ["attach", agent, "--now"] : ["attach", agent];
        var code = CliApp.RunAsync(args, attachEnv).GetAwaiter().GetResult();
        // Research R2: one line on the plain terminal before the console comes back.
        System.Console.Out.WriteLine($"{agent}: the CLI exited with code {code}; back to the console.");
        return code;
    }
}
