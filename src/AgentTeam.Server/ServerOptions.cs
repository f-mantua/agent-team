namespace AgentTeam.Server;

/// <summary>Host options (research.md R12).</summary>
public sealed record ServerOptions
{
    public const int DefaultPort = 5199;

    public int Port { get; init; } = DefaultPort;

    /// <summary>The instance's data folder (default ~/.agent-team or AGENT_TEAM_HOME).</summary>
    public string DataDir { get; init; } = DefaultDataDir();

    /// <summary>In-memory store (tests and development). If false, SQLite in DataDir is used.</summary>
    public bool UseInMemoryStore { get; init; }

    /// <summary>Web host customization (tests use it for UseTestServer). If set, the URL is not configured.</summary>
    public Action<Microsoft.AspNetCore.Hosting.IWebHostBuilder>? ConfigureWebHost { get; init; }

    public TimeProvider? Time { get; init; }

    public static string DefaultDataDir() =>
        Environment.GetEnvironmentVariable("AGENT_TEAM_HOME") is { Length: > 0 } home
            ? home
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".agent-team");
}
