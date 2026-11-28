namespace AgentTeam.Server;

/// <summary>Opzioni dell'host (research.md R12).</summary>
public sealed record ServerOptions
{
    public const int DefaultPort = 5199;

    public int Port { get; init; } = DefaultPort;

    /// <summary>Cartella dati dell'istanza (default ~/.agent-team o AGENT_TEAM_HOME).</summary>
    public string DataDir { get; init; } = DefaultDataDir();

    /// <summary>Store in memoria (test e sviluppo). Se false si usa SQLite in DataDir.</summary>
    public bool UseInMemoryStore { get; init; }

    /// <summary>Personalizzazione del web host (i test lo usano per UseTestServer). Se valorizzato non si imposta l'URL.</summary>
    public Action<Microsoft.AspNetCore.Hosting.IWebHostBuilder>? ConfigureWebHost { get; init; }

    public TimeProvider? Time { get; init; }

    public static string DefaultDataDir() =>
        Environment.GetEnvironmentVariable("AGENT_TEAM_HOME") is { Length: > 0 } home
            ? home
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".agent-team");
}
