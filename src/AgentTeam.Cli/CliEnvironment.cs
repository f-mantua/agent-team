using System.Collections;
using AgentTeam.Storage.Sqlite;

namespace AgentTeam.Cli;

/// <summary>
/// Everything the CLI reads from the outside world: folders, environment variables, console and network.
/// Tests build one with temporary folders and the TestServer handler.
/// </summary>
public sealed record CliEnvironment
{
    public const string HomeVariable = "AGENT_TEAM_HOME";
    public const string AgentVariable = "TEAM_AGENT";

    /// <summary>Project (id or name) when there is no --project: set by the runner for its CLI (specs/005 runner.md).</summary>
    public const string ProjectVariable = "AGENT_TEAM_PROJECT";

    /// <summary>Server URL when there is no --server: set by the runner for its CLI (specs/005 runner.md).</summary>
    public const string ServerVariable = "AGENT_TEAM_SERVER";

    public required string CurrentDirectory { get; init; }

    /// <summary>The user's home folder (the default data folder is ~/.agent-team).</summary>
    public required string UserHome { get; init; }

    public IReadOnlyDictionary<string, string?> Variables { get; init; } = new Dictionary<string, string?>();

    // System.Console spelled out: AgentTeam.Cli.Console (006, the team console) would hide it.
    public TextWriter Out { get; init; } = System.Console.Out;

    public TextWriter Error { get; init; } = System.Console.Error;

    /// <summary>Raw standard input (team permit: the Copilot hook request, the MCP stdio transport).</summary>
    public Func<Stream> OpenStandardInput { get; init; } = System.Console.OpenStandardInput;

    /// <summary>Standard input as text (answers to confirmations such as up's wider-permissions question).</summary>
    public TextReader In { get; init; } = System.Console.In;

    /// <summary>True when standard input is a terminal: only then may a command ask the person a question.</summary>
    public bool InputIsTerminal { get; init; } = !System.Console.IsInputRedirected;

    /// <summary>True when standard output is a terminal (006: `team console` needs one).</summary>
    public bool OutputIsTerminal { get; init; } = !System.Console.IsOutputRedirected;

    /// <summary>Raw standard output (team permit --mcp: the MCP stdio transport writes JSON-RPC here).</summary>
    public Func<Stream> OpenStandardOutput { get; init; } = System.Console.OpenStandardOutput;

    /// <summary>Starts the agent CLIs (runner turns, attach, up); tests use a fake.</summary>
    public Runner.IProcessHost Processes { get; init; } = new Runner.ProcessHost();

    /// <summary>The running `team` executable: what `up` starts as `run-agent` and what turns put in the permit MCP config and hook.</summary>
    public string TeamExecutable { get; init; } = Environment.ProcessPath ?? "team";

    /// <summary>How long `team stop` waits for runners to stop (contracts/cli.md: 10 s).</summary>
    public TimeSpan StopWait { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>HTTP handler to use instead of the real one (tests: TestServer). Never disposed by the CLI.</summary>
    public HttpMessageHandler? HttpHandler { get; init; }

    /// <summary>Server connection timeout (R12: server down → error within 3 s).</summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>Maximum duration of a single `team wait` long-poll.</summary>
    public TimeSpan MaxWaitPerCall { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>How long `team wait --until-message` keeps retrying an unreachable server before it fails (T-15).</summary>
    public TimeSpan ServerGoneLimit { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>Maximum duration of a single POST questions call of `team ask` (server limit: 120 s).</summary>
    public TimeSpan MaxAskPerCall { get; init; } = TimeSpan.FromSeconds(120);

    /// <summary>Interval between repeated checks (ask after the first call, watch reconnection).</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(1);

    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>Opens a url in the default browser; false if it could not (tests: a fake that never opens one).</summary>
    public Func<string, bool> OpenBrowser { get; init; } = BrowserOpener.Open;

    /// <summary>Runs the team console UI (006); tests use a fake or a headless host.</summary>
    public Func<Console.ConsoleStart, CancellationToken, Task<int>> RunConsole { get; init; } = Console.ConsoleHost.RunAsync;

    /// <summary>
    /// Runs a command in the Compose deployment of a folder (`docker compose exec -T server …`): its stdout, or null when it
    /// failed. Tests use a fake.
    /// </summary>
    public Func<string, IReadOnlyList<string>, string?, CancellationToken, Task<string?>> ComposeExec { get; init; } = RunComposeExecAsync;

    private static async Task<string?> RunComposeExecAsync(string folder, IReadOnlyList<string> command, string? input, CancellationToken ct)
    {
        var info = new System.Diagnostics.ProcessStartInfo("docker")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardInput = input != null,
            WorkingDirectory = folder,
        };
        foreach (var argument in (string[])["compose", "exec", "-T", "server", .. command])
        {
            info.ArgumentList.Add(argument);
        }
        using var process = System.Diagnostics.Process.Start(info) ?? throw new IOException("Docker Compose unavailable.");
        // Keep private volume contents off the command line.
        if (input != null)
        {
            await using var stdin = process.StandardInput.BaseStream;
            await stdin.WriteAsync(System.Text.Encoding.UTF8.GetBytes(input), ct);
        }
        var output = await process.StandardOutput.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        return process.ExitCode == 0 ? output : null;
    }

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
    private static readonly TimeSpan ExitWait = TimeSpan.FromSeconds(5);

    /// <summary>Tries each command for the current platform; true as soon as one succeeds. Never throws.</summary>
    public static bool Open(string url)
    {
        // WSL passes the URL directly despite its visibility in process arguments because
        // Windows browsers cannot reliably read a redirect file in the Linux temporary folder.
        var platform = CurrentPlatform();
        if (platform == BrowserPlatform.Wsl) return Commands(url, platform).Any(TryRun);
        try
        {
            using var file = CreateRedirect(url);
            var path = file.Name;
            if (OperatingSystem.IsWindows())
            {
                using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
            }
            else if (!Commands(path, platform).Any(TryRun)) return false;
            // Openers may return before the browser reads the file. The CLI also prints the link.
            Thread.Sleep(TimeSpan.FromSeconds(2));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    /// <summary>Keep the URL out of launcher arguments. The caller keeps the file open until the browser has started.</summary>
    public static FileStream CreateRedirect(string url)
    {
        var path = Path.Combine(Path.GetTempPath(), $"agent-team-{Guid.NewGuid():N}.html");
        var file = FilePermissions.CreatePrivate(path, FileShare.Read | FileShare.Delete, FileOptions.DeleteOnClose);
        try
        {
            using var writer = new StreamWriter(file, leaveOpen: true);
            writer.Write($"<meta name=referrer content=no-referrer><meta http-equiv=refresh content=\"0;url={System.Net.WebUtility.HtmlEncode(url)}\">");
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    public static BrowserPlatform CurrentPlatform()
    {
        if (OperatingSystem.IsWindows())
        {
            return BrowserPlatform.Windows;
        }
        if (OperatingSystem.IsMacOS())
        {
            return BrowserPlatform.MacOS;
        }
        string? procVersion = null;
        try
        {
            procVersion = File.ReadAllText("/proc/version");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return DetectLinux(new Dictionary<string, string?> { ["WSL_DISTRO_NAME"] = Environment.GetEnvironmentVariable("WSL_DISTRO_NAME") },
            procVersion);
    }

    /// <summary>WSL when WSL_DISTRO_NAME is set or /proc/version mentions Microsoft; plain Linux otherwise.</summary>
    public static BrowserPlatform DetectLinux(IReadOnlyDictionary<string, string?> variables, string? procVersion) =>
        variables.TryGetValue("WSL_DISTRO_NAME", out var distro) && !string.IsNullOrEmpty(distro)
        || procVersion?.Contains("microsoft", StringComparison.OrdinalIgnoreCase) == true
            ? BrowserPlatform.Wsl
            : BrowserPlatform.Linux;

    /// <summary>The commands to try, in order. Token-bearing URLs yield no commands outside WSL.</summary>
    public static IReadOnlyList<BrowserCommand> Commands(string url, BrowserPlatform platform) =>
        platform != BrowserPlatform.Wsl && Contracts.SecretRedaction.Clean(url) != url ? [] : platform switch
    {
        BrowserPlatform.Wsl => [new("wslview", [url]), CmdStart("cmd.exe", url)],
        BrowserPlatform.MacOS => [new("open", [url])],
        BrowserPlatform.Windows => [CmdStart("cmd", url)],
        _ => [new("xdg-open", [url])],
    };

    /// <summary>
    /// `cmd /c start "" &lt;url&gt;`: the empty title stops start from taking the url as the window title, and cmd
    /// metacharacters (&amp; in particular) are escaped with ^ so the whole url reaches start. URLs contain no spaces.
    /// </summary>
    private static BrowserCommand CmdStart(string cmd, string url)
    {
        var escaped = new System.Text.StringBuilder(url.Length + 8);
        foreach (var c in url)
        {
            if (c is '^' or '&' or '|' or '<' or '>' or '(' or ')' or '%' or '!' or '"')
            {
                escaped.Append('^');
            }
            escaped.Append(c);
        }
        return new BrowserCommand(cmd, ["/c", "start", "\"\"", escaped.ToString()]);
    }

    private static bool TryRun(BrowserCommand command)
    {
        try
        {
            // No redirection: a browser started by the opener may outlive the CLI and must not inherit our pipes.
            var info = new System.Diagnostics.ProcessStartInfo(command.FileName) { UseShellExecute = false, CreateNoWindow = true };
            if (command.FileName == "cmd.exe" && Directory.Exists("/mnt/c"))
            {
                // From WSL, cmd.exe warns about (and does not support) a Linux current directory.
                info.WorkingDirectory = "/mnt/c";
            }
            if (OperatingSystem.IsWindows())
            {
                // On Windows ArgumentList would quote the empty title; cmd needs the line as written.
                info.Arguments = string.Join(' ', command.Arguments);
            }
            else
            {
                foreach (var argument in command.Arguments)
                {
                    info.ArgumentList.Add(argument);
                }
            }
            using var process = System.Diagnostics.Process.Start(info);
            if (process is null)
            {
                return false;
            }
            // Openers return quickly; one still running after the wait is taken as a browser that started.
            return !process.WaitForExit(ExitWait) || process.ExitCode == 0;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }
}
