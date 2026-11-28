using System.Text.Json;

namespace AgentTeam.Cli.Config;

/// <summary>Token degli agenti in `credentials.json` nella cartella dati: { projectId: { agente: token } } (R8).</summary>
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

        Directory.CreateDirectory(dataDirectory);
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
            throw new CliException(Contracts.ErrorCodes.ValidationError, $"File delle credenziali non valido: {FilePath} ({ex.Message}).");
        }
    }
}
