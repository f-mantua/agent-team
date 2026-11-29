using System.Text.Json;

namespace AgentTeam.Cli.Config;

/// <summary>Agent tokens in `credentials.json` in the data folder: { projectId: { agent: token } } (R8).</summary>
public sealed class CredentialStore(string dataDirectory)
{
    public string FilePath { get; } = Path.Combine(dataDirectory, "credentials.json");

    public void Save(string projectId, string agent, string token)
    {
        var all = ReadAll();
        if (!all.TryGetValue(projectId, out var agents))
        {
            all[projectId] = agents = [];
        }
        agents[agent] = token;

        AgentTeam.Storage.Sqlite.FilePermissions.OwnerOnlyFolder(dataDirectory);
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, "");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        File.WriteAllText(temp, JsonSerializer.Serialize(all, JsonFiles.Options) + "\n");
        File.Move(temp, FilePath, overwrite: true);
    }

    public string? Get(string projectId, string agent) =>
        ReadAll().TryGetValue(projectId, out var agents) && agents.TryGetValue(agent, out var token) ? token : null;

    private Dictionary<string, Dictionary<string, string>> ReadAll()
    {
        if (!File.Exists(FilePath))
        {
            return [];
        }
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(File.ReadAllText(FilePath)) ?? [];
        }
        catch (JsonException ex)
        {
            throw new CliException(Contracts.ErrorCodes.ValidationError, $"Invalid credentials file: {FilePath} ({ex.Message}).");
        }
    }
}
