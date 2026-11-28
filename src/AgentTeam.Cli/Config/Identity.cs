namespace AgentTeam.Cli.Config;

/// <summary>Chi sta eseguendo il comando (R8): --as, poi TEAM_AGENT, poi human.</summary>
public static class Identity
{
    public const string Human = "human";

    public static string Resolve(string? asOption, CliEnvironment env)
    {
        var name = !string.IsNullOrWhiteSpace(asOption) ? asOption
            : env.Variable(CliEnvironment.AgentVariable) is { Length: > 0 } fromEnv ? fromEnv
            : Human;
        return name.Trim().ToLowerInvariant();
    }
}
