using System.Text.Json;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Config;

/// <summary>`.team/config.json` (contracts/cli.md): committabile, senza segreti.</summary>
public sealed record ProjectConfig
{
    public const string DirectoryName = ".team";
    public const string FileName = "config.json";

    public required string ProjectId { get; init; }
    public required string Name { get; init; }
    public required string Server { get; init; }
    public BoardConfigDto Board { get; init; } = new();
    public string ProtocolVersion { get; init; } = Protocol.Version;

    public static string PathIn(string root) => Path.Combine(root, DirectoryName, FileName);

    public void Save(string root)
    {
        Directory.CreateDirectory(Path.Combine(root, DirectoryName));
        File.WriteAllText(PathIn(root), JsonSerializer.Serialize(this, JsonFiles.Options) + "\n");
    }

    /// <summary>Cerca `.team/config.json` risalendo da <paramref name="startDirectory"/> (come git con `.git`).</summary>
    public static (ProjectConfig Config, string Root)? Find(string startDirectory)
    {
        for (var dir = new DirectoryInfo(startDirectory); dir is not null; dir = dir.Parent)
        {
            var path = PathIn(dir.FullName);
            if (File.Exists(path))
            {
                return (Load(path), dir.FullName);
            }
        }
        return null;
    }

    private static ProjectConfig Load(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<ProjectConfig>(File.ReadAllText(path), JsonFiles.Options)
                ?? throw new JsonException("file vuoto");
        }
        catch (JsonException ex)
        {
            throw new CliException(ErrorCodes.ValidationError, $"File di configurazione non valido: {path} ({ex.Message}).");
        }
    }
}

/// <summary>Opzioni JSON per i file scritti dalla CLI: come <see cref="TeamJson"/>, indentati.</summary>
internal static class JsonFiles
{
    public static JsonSerializerOptions Options { get; } = new(TeamJson.Options) { WriteIndented = true };
}
