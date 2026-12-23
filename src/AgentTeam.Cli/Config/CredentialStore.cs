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
    public void Save(string projectId, string agent, string token, string? server = null) =>
        file.Update(all =>
        {
            if (!all.TryGetValue(projectId, out var agents))
            {
                all[projectId] = agents = [];
            }
            if (server != null) agents[OriginKey(agent)] = Origin(server);
            else agents.Remove(OriginKey(agent));
            agents[agent] = token;
            return all;
        });

    private static string OriginKey(string agent) => "@origin:" + agent;

    public static string Origin(string server)
    {
        if (!Uri.TryCreate(server, UriKind.Absolute, out var uri) || uri.AbsolutePath != "/" ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            !(uri.Scheme == "https" || (uri.Scheme == "http" && uri.IsLoopback)))
            throw new CliException(Contracts.ErrorCodes.ValidationError, "Use an HTTPS server origin or local loopback HTTP.");
        return uri.GetLeftPart(UriPartial.Authority);
    }

    public string? Get(string projectId, string agent, string server)
    {
        var entries = file.Read().GetValueOrDefault(projectId);
        if (entries == null || !entries.TryGetValue(agent, out var token)) return null;
        if (entries.GetValueOrDefault(OriginKey(agent)) != Origin(server))
            throw new CliException(Contracts.ErrorCodes.Unauthorized, "Credential has no binding to this server. Confirm the trusted origin with the owner.");
        return token;
    }

    public bool Trusted(string projectId, string server) =>
        file.Read().GetValueOrDefault(projectId)?.Any(pair => pair.Key.StartsWith("@origin:", StringComparison.Ordinal)
            && pair.Value == Origin(server)) == true;

    public string? Get(string projectId, string agent) =>
        file.Read().TryGetValue(projectId, out var agents) && agents.TryGetValue(agent, out var token) ? token : null;

    /// <summary>The project ids holding a token for <paramref name="agent"/> (006: known projects need a human token).</summary>
    public IReadOnlySet<string> ProjectsWith(string agent) =>
        file.Read().Where(p => p.Value.ContainsKey(agent)).Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
}
