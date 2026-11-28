using System.Collections;

namespace AgentTeam.Cli;

/// <summary>
/// Everything the CLI reads from the outside world: folders, environment variables, console and network.
/// Tests build one with temporary folders and the TestServer handler.
/// </summary>
public sealed record CliEnvironment
{
    public const string HomeVariable = "AGENT_TEAM_HOME";
    public const string AgentVariable = "TEAM_AGENT";

    public required string CurrentDirectory { get; init; }

    /// <summary>The user's home folder (the default data folder is ~/.agent-team).</summary>
    public required string UserHome { get; init; }

    public IReadOnlyDictionary<string, string?> Variables { get; init; } = new Dictionary<string, string?>();

    public TextWriter Out { get; init; } = Console.Out;

    public TextWriter Error { get; init; } = Console.Error;

    /// <summary>HTTP handler to use instead of the real one (tests: TestServer). Never disposed by the CLI.</summary>
    public HttpMessageHandler? HttpHandler { get; init; }

    /// <summary>Server connection timeout (R12: server down → error within 3 s).</summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>Maximum duration of a single `team wait` long-poll.</summary>
    public TimeSpan MaxWaitPerCall { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Maximum duration of a single POST questions call of `team ask` (server limit: 120 s).</summary>
    public TimeSpan MaxAskPerCall { get; init; } = TimeSpan.FromSeconds(120);

    /// <summary>Interval between repeated checks (ask after the first call, watch reconnection).</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(1);

    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>Opens a url in the default browser; false if it could not (tests: a fake that never opens one).</summary>
    public Func<string, bool> OpenBrowser { get; init; } = BrowserOpener.Open;

    /// <summary>The instance's data folder: AGENT_TEAM_HOME or ~/.agent-team.</summary>
    public string DataDirectory => Variable(HomeVariable) is { Length: > 0 } home
        ? home
        : Path.Combine(UserHome, ".agent-team");

    public string? Variable(string name) => Variables.TryGetValue(name, out var value) ? value : null;

    /// <summary>The process's real environment.</summary>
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

/// <summary>Where the CLI runs, for opening the browser (research R10).</summary>
public enum BrowserPlatform
{
    Linux,
    Wsl,
    MacOS,
    Windows,
}

/// <summary>A command that opens a url: program and arguments (passed verbatim, no shell).</summary>
public sealed record BrowserCommand(string FileName, IReadOnlyList<string> Arguments);

/// <summary>Opens the default browser: xdg-open, wslview / cmd.exe start (WSL), open (macOS), cmd start (Windows).</summary>
public static class BrowserOpener
{
    public static bool Open(string url) => throw new NotImplementedException();

    public static BrowserPlatform DetectLinux(IReadOnlyDictionary<string, string?> variables, string? procVersion) =>
        throw new NotImplementedException();

    public static IReadOnlyList<BrowserCommand> Commands(string url, BrowserPlatform platform) =>
        throw new NotImplementedException();
}
