using AgentTeam.Contracts;

namespace AgentTeam.Cli.Config;

/// <summary>`.team/config.json` (contracts/cli.md): committabile, senza segreti.</summary>
public sealed record ProjectConfig
{
    public required string ProjectId { get; init; }
    public required string Name { get; init; }
    public required string Server { get; init; }
    public BoardConfigDto Board { get; init; } = new();
    public string ProtocolVersion { get; init; } = Protocol.Version;

    public void Save(string root) => throw new NotImplementedException();

    public static (ProjectConfig Config, string Root)? Find(string startDirectory) => throw new NotImplementedException();
}
