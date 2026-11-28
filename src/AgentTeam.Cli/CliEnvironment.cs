using System.Collections;

namespace AgentTeam.Cli;

/// <summary>
/// Tutto ciò che la CLI legge dal mondo esterno: cartelle, variabili d'ambiente, console e rete.
/// I test ne costruiscono uno con cartelle temporanee e l'handler del TestServer.
/// </summary>
public sealed record CliEnvironment
{
    public const string HomeVariable = "AGENT_TEAM_HOME";
    public const string AgentVariable = "TEAM_AGENT";

    public required string CurrentDirectory { get; init; }

    /// <summary>Cartella home dell'utente (la cartella dati di default è ~/.agent-team).</summary>
    public required string UserHome { get; init; }

    public IReadOnlyDictionary<string, string?> Variables { get; init; } = new Dictionary<string, string?>();

    public TextWriter Out { get; init; } = Console.Out;

    public TextWriter Error { get; init; } = Console.Error;

    /// <summary>Handler HTTP da usare al posto di quello reale (test: TestServer). Non viene mai disposto dalla CLI.</summary>
    public HttpMessageHandler? HttpHandler { get; init; }

    /// <summary>Timeout di connessione al server (R12: server giù → errore entro 3 s).</summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>Durata massima di un singolo long-poll di `team wait`.</summary>
    public TimeSpan MaxWaitPerCall { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Durata massima di una singola chiamata POST questions di `team ask` (limite del server: 120 s).</summary>
    public TimeSpan MaxAskPerCall { get; init; } = TimeSpan.FromSeconds(120);

    /// <summary>Intervallo tra due controlli ripetuti (ask oltre la prima chiamata, riconnessione di watch).</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(1);

    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>Cartella dati dell'istanza: AGENT_TEAM_HOME oppure ~/.agent-team.</summary>
    public string DataDirectory => Variable(HomeVariable) is { Length: > 0 } home
        ? home
        : Path.Combine(UserHome, ".agent-team");

    public string? Variable(string name) => Variables.TryGetValue(name, out var value) ? value : null;

    /// <summary>Ambiente reale del processo.</summary>
    public static CliEnvironment FromProcess()
    {
        var variables = new Dictionary<string, string?>();
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            variables[(string)entry.Key] = entry.Value as string;
        }
        return new CliEnvironment
        {
            CurrentDirectory = Directory.GetCurrentDirectory(),
            UserHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Variables = variables,
        };
    }
}
