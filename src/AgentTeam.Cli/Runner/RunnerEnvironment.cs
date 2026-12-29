namespace AgentTeam.Cli.Runner;

/// <summary>
/// The environment of the agent's CLI, the same for turns and attach (contracts/runner.md): the adapter's variables
/// plus TEAM_AGENT, AGENT_TEAM_RUNNER=1, AGENT_TEAM_RUNNER_DIR, AGENT_TEAM_PROJECT and AGENT_TEAM_SERVER (these win).
/// </summary>
public static class RunnerEnvironment
{
    public const string Runner = "AGENT_TEAM_RUNNER";
    public const string RunnerDir = "AGENT_TEAM_RUNNER_DIR";

    public static CliInvocation Apply(CliInvocation invocation, RunnerFiles files, RunnerAgent agent)
    {
        // Prompts are already scrubbed. Never silently rewrite model or permission flags.
        if (invocation.Arguments.Any(arg => Contracts.SecretRedaction.Clean(arg) != arg))
            throw new CliException(Contracts.ErrorCodes.ValidationError, "Refusing a credential-shaped CLI argument.");
        var environment = new Dictionary<string, string>(invocation.Environment, StringComparer.Ordinal)
        {
            [CliEnvironment.AgentVariable] = agent.Agent.Name,
            [Runner] = "1",
            [RunnerDir] = files.Directory,
            [CliEnvironment.ProjectVariable] = agent.ProjectId,
            [CliEnvironment.ServerVariable] = agent.ServerUrl,
        };
        return invocation with { Environment = environment };
    }
}
