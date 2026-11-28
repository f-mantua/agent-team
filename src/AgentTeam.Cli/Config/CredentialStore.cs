namespace AgentTeam.Cli.Config;

/// <summary>Token degli agenti in `credentials.json` nella cartella dati: { projectId: { agente: token } }.</summary>
public sealed class CredentialStore(string dataDirectory)
{
    public string FilePath { get; } = Path.Combine(dataDirectory, "credentials.json");

    public void Save(string projectId, string agent, string token) => throw new NotImplementedException();

    public string? Get(string projectId, string agent) => throw new NotImplementedException();
}
