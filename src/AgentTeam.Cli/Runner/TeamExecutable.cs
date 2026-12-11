using AgentTeam.Contracts;

namespace AgentTeam.Cli.Runner;

/// <summary>
/// The `team` executable to start (runners, permit MCP server, Copilot hook), shared by up, run-agent and attach:
/// a `dotnet run` build runs under the dotnet host, which cannot be started as `team`.
/// </summary>
public static class TeamExecutable
{
    public static string Require(CliEnvironment env)
    {
        var path = env.TeamExecutable;
        var name = Path.GetFileName(path.Replace('\\', '/'));
        if (string.Equals(name, "dotnet", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            throw new CliException(ErrorCodes.ValidationError,
                $"The team executable is the dotnet host ({path}): run the installed team (dotnet tool or executable), not dotnet run.",
                new() { ["field"] = "team" });
        }
        return path;
    }
}
