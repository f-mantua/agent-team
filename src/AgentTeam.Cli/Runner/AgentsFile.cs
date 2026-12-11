namespace AgentTeam.Cli.Runner;

/// <summary>`.team/agents.json` (specs/005 contracts/agents-file.md): the agents `team up` starts.</summary>
public static class AgentsFile
{
    public const string FileName = "agents.json";

    public static string PathIn(string projectRoot) => Path.Combine(projectRoot, Config.ProjectConfig.DirectoryName, FileName);

    public const string Example = "";

    public static IReadOnlyList<AgentSpec> Load(string projectRoot) => throw new NotImplementedException();
}
