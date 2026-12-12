namespace AgentTeam.Cli.Config;

/// <summary>Who is running the command (R8): --as, then TEAM_AGENT, then human.</summary>
public static class Identity
{
    public const string Human = "human";

    /// <summary>
    /// HOTFIX-005: inside an agent session (TEAM_AGENT or AGENT_TEAM_RUNNER set) `--as` may only name TEAM_AGENT, so a
    /// turn auto-allowed to run `team` cannot act as human (answering permit's questions) or as another agent. Null when
    /// allowed, otherwise why not.
    /// </summary>
    public static string? AgentSessionRefusal(string? asOption, CliEnvironment env)
    {
        if (SessionVariable(env) is null)
        {
            return null;
        }
        var agent = env.Variable(CliEnvironment.AgentVariable);
        if (string.IsNullOrEmpty(agent))
        {
            return $"refused inside an agent session: {RunnerVariable} is set without {CliEnvironment.AgentVariable}";
        }
        if (string.IsNullOrWhiteSpace(agent))
        {
            return $"refused inside an agent session: {CliEnvironment.AgentVariable} is set but blank";
        }
        var self = agent.Trim().ToLowerInvariant();
        if (AgentTeam.Core.Domain.Names.IsReserved(self))
        {
            // Tester's bug on T-13: a turn can rewrite TEAM_AGENT in its own command (TEAM_AGENT=human team answer ...).
            return $"refused inside an agent session: {self} is a reserved name, not an agent";
        }
        if (string.IsNullOrWhiteSpace(asOption) || asOption.Trim().ToLowerInvariant() == self)
        {
            return null;
        }
        return $"refused inside an agent session: you are {self}";
    }

    /// <summary>Set by the runner in its CLI's environment (same as RunnerEnvironment.Runner).</summary>
    public const string RunnerVariable = "AGENT_TEAM_RUNNER";

    /// <summary>True inside an agent session: TEAM_AGENT or AGENT_TEAM_RUNNER set.</summary>
    public static bool InAgentSession(CliEnvironment env) => SessionVariable(env) is not null;

    /// <summary>
    /// The one test for 'inside an agent session' (PR #15 review 6): the first of TEAM_AGENT, AGENT_TEAM_RUNNER that is set
    /// to anything non-empty (a blank TEAM_AGENT included), or null.
    /// </summary>
    public static string? SessionVariable(CliEnvironment env) =>
        new[] { CliEnvironment.AgentVariable, RunnerVariable }.FirstOrDefault(v => !string.IsNullOrEmpty(env.Variable(v)));

    public static string Resolve(string? asOption, CliEnvironment env)
    {
        var name = !string.IsNullOrWhiteSpace(asOption) ? asOption
            : env.Variable(CliEnvironment.AgentVariable) is { Length: > 0 } fromEnv ? fromEnv
            : Human;
        return name.Trim().ToLowerInvariant();
    }
}
