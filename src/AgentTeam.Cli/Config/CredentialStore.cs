namespace AgentTeam.Cli.Config;

/// <summary>Agent tokens in `credentials.json` in the data folder: { projectId: { agent: token } } (R8).</summary>
public sealed class CredentialStore(string dataDirectory)
{
    private readonly AtomicJsonFile<Dictionary<string, Dictionary<string, string>>> file =
        new(Path.Combine(dataDirectory, "credentials.json"), () => [])
        {
            // A broken credentials file is an error, never set aside (it holds the only copy of the tokens).
            OnInvalid = (path, ex) => new CliException(Contracts.ErrorCodes.ValidationError, $"Invalid credentials file: {path} ({ex.Message})."),
        };

    public string FilePath => file.Path;

    /// <summary>
    /// Read-modify-write under an exclusive lock file shared by every CLI process (several agents join at the same
    /// moment), through a unique temporary file created owner-only before the token is written, then an atomic rename
    /// (<see cref="AtomicJsonFile{T}"/>).
    /// </summary>
    public void Save(string projectId, string agent, string token) =>
        file.Update(all =>
        {
            if (!all.TryGetValue(projectId, out var agents))
            {
                all[projectId] = agents = [];
            }
            agents[agent] = token;
            return all;
        });

    public string? Get(string projectId, string agent) =>
        file.Read().TryGetValue(projectId, out var agents) && agents.TryGetValue(agent, out var token) ? token : null;

    /// <summary>The project ids holding a token for <paramref name="agent"/> (006: known projects need a human token).</summary>
    public IReadOnlySet<string> ProjectsWith(string agent) =>
        file.Read().Where(p => p.Value.ContainsKey(agent)).Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
}
