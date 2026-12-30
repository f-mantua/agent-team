namespace AgentTeam.Cli.Runner;

/// <summary>
/// The environment of the agent's CLI, the same for turns and attach (contracts/runner.md): the adapter's variables
/// plus TEAM_AGENT, AGENT_TEAM_RUNNER=1, AGENT_TEAM_RUNNER_DIR, AGENT_TEAM_PROJECT and AGENT_TEAM_SERVER (these win), and
/// for an imported Docker server the variable that makes the CLI trust its certificate (<see cref="ServerCertificateTrust"/>).
/// </summary>
public static class RunnerEnvironment
{
    public const string Runner = "AGENT_TEAM_RUNNER";
    public const string RunnerDir = "AGENT_TEAM_RUNNER_DIR";

    /// <param name="invocation">The CLI's command from its adapter.</param>
    /// <param name="files">The runner's folder.</param>
    /// <param name="agent">The agent, its project and server.</param>
    /// <param name="inherited">Reads a variable the CLI would inherit (tests); default: this process's environment.</param>
    public static CliInvocation Apply(CliInvocation invocation, RunnerFiles files, RunnerAgent agent, Func<string, string?>? inherited = null)
    {
        // Never block a turn or rewrite file paths or permission rules on a shape match.
        var arguments = invocation.Arguments.ToArray();
        for (var i = 1; i < arguments.Length; i++)
            if (arguments[i - 1] is "--model" or "-m")
                arguments[i] = Contracts.SecretRedaction.Clean(arguments[i]);
        var environment = new Dictionary<string, string>(invocation.Environment, StringComparer.Ordinal)
        {
            [CliEnvironment.AgentVariable] = agent.Agent.Name,
            [Runner] = "1",
            [RunnerDir] = files.Directory,
            [CliEnvironment.ProjectVariable] = agent.ProjectId,
            [CliEnvironment.ServerVariable] = agent.ServerUrl,
        };
        ServerCertificateTrust.Apply(environment, files, agent, invocation.WorkingDirectory, inherited ?? Environment.GetEnvironmentVariable);
        return invocation with { Environment = environment, Arguments = arguments };
    }
}
