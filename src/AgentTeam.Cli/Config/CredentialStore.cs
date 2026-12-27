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
            if (server == null) agents[agent] = token;
            else
            {
                // Migrate the first v2 format without discarding the previous origin.
                if (agents.Remove(OriginKey(agent), out var prior) && agents.Remove(agent, out var saved))
                    agents[Key(agent, prior)] = saved;
                agents[Key(agent, Origin(server))] = token;
            }
            return all;
        });

    /// <summary>An offline reset revokes every prior human credential for this project, regardless of origin.</summary>
    public void SaveResetHuman(string projectId, string token, string server) =>
        file.Update(all =>
        {
            if (!all.TryGetValue(projectId, out var entries))
                all[projectId] = entries = [];

            // Remove legacy and first-v2 entries as well as credentials bound to individual origins.
            entries.Remove(Identity.Human);
            entries.Remove(OriginKey(Identity.Human));
            var prefix = Key(Identity.Human, "");
            foreach (var key in entries.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
                entries.Remove(key);
            entries[Key(Identity.Human, Origin(server))] = token;
            return all;
        });

    private static string OriginKey(string agent) => "@origin:" + agent;
    private static string Key(string agent, string origin) => "@bound:" + agent + "|" + origin;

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
        if (entries == null) return null;
        var origin = Origin(server);
        if (entries.TryGetValue(Key(agent, origin), out var scoped)) return scoped;
        return entries.GetValueOrDefault(OriginKey(agent)) == origin ? entries.GetValueOrDefault(agent) : null;
    }

    public bool Trusted(string projectId, string server)
    {
        var origin = Origin(server);
        return file.Read().GetValueOrDefault(projectId)?.Any(pair =>
            (pair.Key.StartsWith("@origin:", StringComparison.Ordinal) && pair.Value == origin) ||
            (pair.Key.StartsWith("@bound:", StringComparison.Ordinal) && pair.Key.EndsWith("|" + origin, StringComparison.Ordinal))) == true;
    }

    /// <summary>
    /// The project's credentials saved before protocol v2 ({ agent: token }, no origin). Unusable until the human binds
    /// them (<see cref="BindLegacy"/>).
    /// </summary>
    public IReadOnlyDictionary<string, string> Legacy(string projectId) =>
        file.Read().TryGetValue(projectId, out var entries) ? Legacy(entries) : new Dictionary<string, string>();

    private static Dictionary<string, string> Legacy(Dictionary<string, string> entries) =>
        entries.Where(p => !p.Key.StartsWith('@') && !entries.ContainsKey(OriginKey(p.Key))).ToDictionary(StringComparer.Ordinal);

    /// <summary>
    /// Binds the project's legacy credentials to <paramref name="server"/>, which the human named: never call it with a
    /// server taken from repository configuration. A credential already bound to that origin is newer and is kept.
    /// </summary>
    public IReadOnlyList<string> BindLegacy(string projectId, string server)
    {
        var origin = Origin(server);
        var bound = new List<string>();
        file.Update(all =>
        {
            if (all.TryGetValue(projectId, out var entries))
            {
                foreach (var (agent, token) in Legacy(entries))
                {
                    if (entries.TryAdd(Key(agent, origin), token)) bound.Add(agent);
                    entries.Remove(agent);
                }
            }
            return all;
        });
        return bound;
    }

    /// <summary>
    /// The human credentials bound to <paramref name="server"/> in the content of another credentials.json (the one an
    /// offline reset leaves in the Compose volume).
    /// </summary>
    public static (List<(string Project, string Token)> Matches, bool OtherOrigins, string? Remaining)
        SplitHumanCredentials(string content, string server)
    {
        var key = Key(Identity.Human, Origin(server));
        try
        {
            var all = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(content) ?? [];
            var prefix = Key(Identity.Human, "");
            var otherOrigins = all.Values.Any(entries => entries.Keys.Any(k => k != key && k.StartsWith(prefix, StringComparison.Ordinal)));
            var matches = new List<(string, string)>();
            foreach (var (project, entries) in all)
                if (entries.Remove(key, out var token))
                    matches.Add((project, token));
            foreach (var (project, _) in matches)
                if (all[project].Count == 0) all.Remove(project);
            return (matches, otherOrigins, all.Count == 0 ? null : System.Text.Json.JsonSerializer.Serialize(all));
        }
        catch (System.Text.Json.JsonException)
        {
            throw new CliException(Contracts.ErrorCodes.ValidationError, "Invalid credentials file in the Compose volume.");
        }
    }

    // Local inspection only. Never guess which credential to use when multiple origins exist.
    public string? Get(string projectId, string agent)
    {
        if (!file.Read().TryGetValue(projectId, out var entries)) return null;
        var matches = entries.Where(pair => pair.Key == agent ||
            pair.Key.StartsWith(Key(agent, ""), StringComparison.Ordinal)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0].Value : null;
    }

    public IReadOnlySet<string> ProjectsWith(string agent) =>
        file.Read().Where(p => p.Value.Keys.Any(k => k == agent || k.StartsWith(Key(agent, ""), StringComparison.Ordinal)))
            .Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
}
