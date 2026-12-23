namespace AgentTeam.Server;

/// <summary>Host options (research.md R12).</summary>
public sealed record ServerOptions
{
    public bool Network { get; init; }
    public Uri? Origin { get; init; }
    public System.Security.Cryptography.X509Certificates.X509Certificate2? Certificate { get; init; }
    public bool LocalCompose { get; init; }

    public const int DefaultPort = 5199;

    public int MessagesPerMinute { get; init; } = 60;

    public int Port { get; init; } = DefaultPort;

    /// <summary>Address to listen on (specs/003 R1): an IP address or "localhost". Loopback by default.</summary>
    public string Host { get; init; } = DefaultHost;

    public const string DefaultHost = "127.0.0.1";

    /// <summary>The URL the server listens on, with IPv6 addresses in brackets.</summary>
    public string Url => Origin?.GetLeftPart(UriPartial.Authority) ?? $"http://{(Host.Contains(':', StringComparison.Ordinal) ? $"[{Host}]" : Host)}:{Port}";

    /// <summary>The instance's data folder (default ~/.agent-team or AGENT_TEAM_HOME).</summary>
    public string DataDir { get; init; } = DefaultDataDir();

    /// <summary>
    /// Creates the store, owned (and disposed) by the host; null: SQLite in <see cref="DataDir"/>. T-17: tests pass their
    /// in-memory store here (it no longer ships in Core).
    /// </summary>
    public Func<AgentTeam.Core.Abstractions.ITeamStore>? Store { get; init; }

    /// <summary>Web host customization (tests use it for UseTestServer). If set, the URL is not configured.</summary>
    public Action<Microsoft.AspNetCore.Hosting.IWebHostBuilder>? ConfigureWebHost { get; init; }

    public TimeProvider? Time { get; init; }

    public static string DefaultDataDir() =>
        Environment.GetEnvironmentVariable("AGENT_TEAM_HOME") is { Length: > 0 } home
            ? home
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".agent-team");
}
