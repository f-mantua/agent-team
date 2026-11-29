using System.Text.Json;

namespace AgentTeam.Cli.Config;

/// <summary>Agent tokens in `credentials.json` in the data folder: { projectId: { agent: token } } (R8).</summary>
public sealed class CredentialStore(string dataDirectory)
{
    public string FilePath { get; } = Path.Combine(dataDirectory, "credentials.json");

    /// <summary>
    /// Read-modify-write under an exclusive lock file shared by every CLI process (several agents join at the same
    /// moment), through a unique temporary file created owner-only before the token is written, then an atomic rename.
    /// </summary>
    public void Save(string projectId, string agent, string token)
    {
        AgentTeam.Storage.Sqlite.FilePermissions.OwnerOnlyFolder(dataDirectory);
        using var gate = AcquireLock();

        var all = ReadAll();
        if (!all.TryGetValue(projectId, out var agents))
        {
            all[projectId] = agents = [];
        }
        agents[agent] = token;

        var temp = Path.Combine(dataDirectory, $".credentials.{Guid.NewGuid():N}.tmp");
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }
            using (var stream = new FileStream(temp, options))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(JsonSerializer.Serialize(all, JsonFiles.Options) + "\n");
            }
            File.Move(temp, FilePath, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private FileStream AcquireLock()
    {
        var path = FilePath + ".lock";
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(Random.Shared.Next(5, 25));
            }
        }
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
