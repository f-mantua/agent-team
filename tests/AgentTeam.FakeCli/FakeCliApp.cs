using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AgentTeam.FakeCli;

/// <summary>
/// Fake `claude` / `copilot` (specs/005-agent-autostart, T030). Persona: `--fake-as &lt;cli&gt;` (the last one wins), else
/// FAKE_CLI_AS, else the executable's name. Every invocation is appended to FAKE_CLI_LOG (JSONL, see
/// <see cref="FakeCliRecord"/>).
///
/// - `--version`: the real format (number from FAKE_CLI_VERSION, default the spike's versions).
/// - with `-p` (headless turn): replays FAKE_CLI_SCRIPT line by line to stdout. FAKE_CLI_SCRIPT is a
///   JSONL file, or a folder holding `&lt;TEAM_AGENT&gt;.jsonl` or `&lt;cli&gt;.jsonl`; default
///   `Recorded/&lt;cli&gt;-first-turn.jsonl`. The session id found in the script's first lines is replaced by
///   the one passed (`--session-id`/`--resume`, with a space for claude, `=` for copilot); placeholders
///   `{{SESSION_ID}}` and `{{AGENT}}` are replaced too. Lines `{"fake":…}` are directives instead of output:
///   `sleep` (ms), `stderr` (text), `stdout` (text), `exit` (code), `exec` (argv, stdin?, wait? = true; `${VAR}`
///   expanded from the environment).
/// - without `-p` (attach): records and exits; with FAKE_CLI_ATTACH_INPUT=1 it first prints a prompt and reads one line
///   from stdin (the terminal), recorded as an `input` event (Stdout = the line).
/// Options: FAKE_CLI_EXIT (exit code at the end), FAKE_CLI_SLEEP_MS (pause after the first line),
/// FAKE_CLI_AUTH_ERROR (1 or a message: prints an auth failure and exits 1 without a turn),
/// FAKE_CLI_IGNORE_SIGINT (1: SIGINT / Ctrl+Break is recorded and ignored; otherwise it ends the turn, exit 130),
/// FAKE_CLI_ENV (more variable names to record, comma-separated).
/// </summary>
internal static partial class FakeCliApp
{
    public static readonly string[] Personas = ["claude", "copilot", "codex"];

    private static readonly string[] RecordedVariables =
    [
        "TEAM_AGENT", "AGENT_TEAM_RUNNER", "AGENT_TEAM_RUNNER_DIR", "AGENT_TEAM_PROJECT", "AGENT_TEAM_SERVER",
        "AGENT_TEAM_HOME", "MCP_TOOL_TIMEOUT", "COPILOT_HOME",
    ];

    public static int Run(string[] args)
    {
        var (cli, argv) = ResolvePersona(args);
        if (cli is null || !Personas.Contains(cli))
        {
            Console.Error.WriteLine($"fake-cli: unknown persona '{cli}' (use --fake-as {string.Join('|', Personas)})");
            return 2;
        }

        var log = new Log(Env("FAKE_CLI_LOG"), cli);
        log.Write(new FakeCliRecord { Event = "start", Argv = argv, Env = SelectedEnvironment() });
        var code = Execute(cli, argv, log);
        log.Write(new FakeCliRecord { Event = "exit", ExitCode = code });
        return code;
    }

    private static int Execute(string cli, string[] argv, Log log)
    {
        if (argv.Contains("--version"))
        {
            var version = Env("FAKE_CLI_VERSION");
            Console.WriteLine(cli switch
            {
                "claude" => $"{version ?? "2.1.341"} (Claude Code)",
                "codex" => $"codex-cli {version ?? "0.178.0"}",
                _ => $"GitHub Copilot CLI {version ?? "1.0.117"}.",
            });
            return 0;
        }

        if (cli == "codex" && argv is ["login", "status", ..])
        {
            // `codex login status`: exit 0 when logged in (FAKE_CLI_AUTH_ERROR set = not logged in).
            if (Env("FAKE_CLI_AUTH_ERROR") is { Length: > 0 })
            {
                Console.Error.WriteLine("Not logged in");
                return 1;
            }

            Console.WriteLine("Logged in using ChatGPT");
            return 0;
        }

        using var interrupted = new CancellationTokenSource();
        var ignore = Env("FAKE_CLI_IGNORE_SIGINT") is "1" or "true";
        void OnInterrupt(PosixSignalContext context)
        {
            log.Write(new FakeCliRecord { Event = "sigint" });
            context.Cancel = true;
            if (!ignore)
            {
                interrupted.Cancel();
            }
        }

        using var sigint = PosixSignalRegistration.Create(PosixSignal.SIGINT, OnInterrupt);
        using var ctrlBreak = OperatingSystem.IsWindows() ? PosixSignalRegistration.Create(PosixSignal.SIGQUIT, OnInterrupt) : null;
        using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, _ => log.Write(new FakeCliRecord { Event = "sigterm" }));

        var finalCode = int.TryParse(Env("FAKE_CLI_EXIT"), out var exit) ? exit : 0;
        var sleep = int.TryParse(Env("FAKE_CLI_SLEEP_MS"), out var ms) ? ms : 0;
        try
        {
            // Headless turn: `-p` for claude and copilot, `exec …` for codex (`resume <id>` alone is the interactive attach).
            var headless = cli == "codex" ? argv is ["exec", ..] : argv.Contains("-p");
            if (!headless)
            {
                Pause(sleep, interrupted.Token);
                if (Env("FAKE_CLI_ATTACH_INPUT") is "1" or "true")
                {
                    Console.WriteLine($"fake-cli {cli}: attached, type a line");
                    var line = Console.In.ReadLine();
                    log.Write(new FakeCliRecord { Event = "input", Stdout = line });
                }
                return finalCode;
            }

            if (Env("FAKE_CLI_AUTH_ERROR") is { Length: > 0 } auth)
            {
                Console.Error.WriteLine(auth != "1" ? auth
                    : cli == "claude" ? "Invalid API key · Please run /login"
                    : cli == "codex" ? "Error: Not logged in. Run `codex login` or set CODEX_API_KEY."
                    : "Error: authentication failed. Please run /login to sign in again.");
                return finalCode != 0 ? finalCode : 1;
            }

            return Replay(cli, argv, log, sleep, interrupted.Token) ?? finalCode;
        }
        catch (OperationCanceledException)
        {
            return 130;
        }
    }

    /// <summary>Writes the script; returns the code of an `exit` directive, or null at the end.</summary>
    private static int? Replay(string cli, string[] argv, Log log, int sleep, CancellationToken ct)
    {
        var session = SessionId(cli, argv);
        var lines = File.ReadAllLines(ScriptPath(cli, argv)).Where(l => l.Trim().Length > 0).ToList();
        var recorded = RecordedSessionId(lines);
        var agent = Env("TEAM_AGENT") ?? "";
        for (var i = 0; i < lines.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var line = lines[i];
            if (session is not null)
            {
                line = line.Replace("{{SESSION_ID}}", session, StringComparison.Ordinal);
                if (recorded is not null)
                {
                    line = line.Replace(recorded, session, StringComparison.Ordinal);
                }
            }

            line = line.Replace("{{AGENT}}", agent, StringComparison.Ordinal);
            if (Directive(line) is { } directive)
            {
                if (RunDirective(directive, log, ct) is { } code)
                {
                    return code;
                }
            }
            else
            {
                Console.Out.WriteLine(line);
                Console.Out.Flush();
            }

            if (i == 0)
            {
                Pause(sleep, ct);
            }
        }

        if (lines.Count == 0)
        {
            Pause(sleep, ct);
        }

        return null;
    }

    private static int? RunDirective(JsonObject directive, Log log, CancellationToken ct)
    {
        switch ((string?)directive["fake"])
        {
            case "sleep":
                Pause((int?)directive["ms"] ?? 0, ct);
                return null;
            case "stderr":
                Console.Error.WriteLine((string?)directive["text"]);
                return null;
            case "stdout":
                Console.Out.WriteLine((string?)directive["text"]);
                Console.Out.Flush();
                return null;
            case "exit":
                return (int?)directive["code"] ?? 0;
            case "exec":
                Exec(directive, log, ct);
                return null;
            default:
                throw new InvalidOperationException($"fake-cli: unknown directive {directive.ToJsonString()}");
        }
    }

    private static void Exec(JsonObject directive, Log log, CancellationToken ct)
    {
        var argv = directive["argv"]!.AsArray().Select(a => Expand((string)a!)).ToList();
        var stdin = (string?)directive["stdin"] is { } text ? Expand(text) : null;
        var wait = (bool?)directive["wait"] ?? true;
        var psi = new ProcessStartInfo(argv[0])
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = wait,
            RedirectStandardError = wait,
        };
        foreach (var arg in argv.Skip(1))
        {
            psi.ArgumentList.Add(arg);
        }

        using var child = Process.Start(psi)!;
        if (stdin is not null)
        {
            child.StandardInput.Write(stdin);
        }

        child.StandardInput.Close();
        if (!wait)
        {
            log.Write(new FakeCliRecord { Event = "exec", ExecArgv = argv, ExecPid = child.Id });
            return;
        }

        var stdout = child.StandardOutput.ReadToEndAsync(ct);
        var stderr = child.StandardError.ReadToEndAsync(ct);
        child.WaitForExitAsync(ct).GetAwaiter().GetResult();
        log.Write(new FakeCliRecord
        {
            Event = "exec",
            ExecArgv = argv,
            ExecPid = child.Id,
            ExitCode = child.ExitCode,
            Stdout = stdout.GetAwaiter().GetResult(),
            Stderr = stderr.GetAwaiter().GetResult(),
        });
    }

    private static string Expand(string value) =>
        VariablePattern().Replace(value, m => Env(m.Groups[1].Value) ?? "");

    [GeneratedRegex(@"\$\{([A-Za-z_][A-Za-z0-9_]*)\}")]
    private static partial Regex VariablePattern();

    private static JsonObject? Directive(string line)
    {
        if (!line.Contains("\"fake\"", StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(line) is JsonObject o && o.ContainsKey("fake") ? o : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void Pause(int ms, CancellationToken ct)
    {
        if (ms > 0)
        {
            Task.Delay(ms, ct).GetAwaiter().GetResult();
        }
    }

    private static string ScriptPath(string cli, string[] argv)
    {
        var script = Env("FAKE_CLI_SCRIPT");
        if (string.IsNullOrEmpty(script))
        {
            return DefaultScript(cli, argv);
        }

        if (!Directory.Exists(script))
        {
            return script;
        }

        var candidates = new[] { Env("TEAM_AGENT"), cli }
            .Where(n => !string.IsNullOrEmpty(n))
            .Select(n => Path.Combine(script, n + ".jsonl"));
        return candidates.FirstOrDefault(File.Exists) ?? DefaultScript(cli, argv);
    }

    private static string DefaultScript(string cli, string[] argv) =>
        Path.Combine(AppContext.BaseDirectory, "Recorded", cli == "codex" && CodexResumeId(argv) is not null ? "codex-resume-turn.jsonl" : cli + "-first-turn.jsonl");

    /// <summary>`exec resume &lt;id&gt; …`: the thread id to continue; null on a first turn.</summary>
    private static string? CodexResumeId(string[] argv)
    {
        var at = Array.IndexOf(argv, "resume");
        if (at < 0)
        {
            return null;
        }

        // Flags may come before the id (`exec resume --json -c k=v <id> <prompt>`): -m, -c and -C take a value.
        for (var i = at + 1; i < argv.Length; i++)
        {
            if (argv[i] is "-m" or "-c" or "-C")
            {
                i++;
            }
            else if (!argv[i].StartsWith('-'))
            {
                return argv[i];
            }
        }

        return null;
    }

    /// <summary>
    /// `--session-id X` / `--resume X` (claude) or `--session-id=X` / `--resume=X` (copilot). Codex chooses its own thread
    /// id: the one after `resume`, else FAKE_CLI_THREAD_ID, else a new one.
    /// </summary>
    private static string? SessionId(string cli, string[] argv)
    {
        if (cli == "codex")
        {
            return CodexResumeId(argv) ?? Env("FAKE_CLI_THREAD_ID") ?? Guid.NewGuid().ToString();
        }

        for (var i = 0; i < argv.Length; i++)
        {
            foreach (var flag in new[] { "--session-id", "--resume" })
            {
                if (cli == "claude" && argv[i] == flag && i + 1 < argv.Length)
                {
                    return argv[i + 1];
                }

                if (argv[i].StartsWith(flag + "=", StringComparison.Ordinal))
                {
                    return argv[i][(flag.Length + 1)..];
                }
            }
        }

        return null;
    }

    /// <summary>The session id of the recording: claude `session_id`, copilot `data.sessionId` or `sessionId`.</summary>
    private static string? RecordedSessionId(IEnumerable<string> lines)
    {
        foreach (var line in lines.Take(50))
        {
            try
            {
                if (JsonNode.Parse(line) is not JsonObject o)
                {
                    continue;
                }

                var id = o["session_id"] ?? o["sessionId"] ?? o["thread_id"] ?? (o["data"] as JsonObject)?["sessionId"];
                if (id is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0 && text != "{{SESSION_ID}}")
                {
                    return text;
                }
            }
            catch (JsonException)
            {
            }
        }

        return null;
    }

    private static (string? Cli, string[] Argv) ResolvePersona(string[] args)
    {
        var rest = new List<string>();
        string? cli = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--fake-as" && i + 1 < args.Length)
            {
                cli = args[++i];
            }
            else if (args[i].StartsWith("--fake-as=", StringComparison.Ordinal))
            {
                cli = args[i]["--fake-as=".Length..];
            }
            else
            {
                rest.Add(args[i]);
            }
        }

        cli ??= Env("FAKE_CLI_AS");
        cli ??= Path.GetFileNameWithoutExtension(Environment.ProcessPath) is { } name && Personas.Contains(name) ? name : null;
        return (cli, rest.ToArray());
    }

    private static Dictionary<string, string?> SelectedEnvironment()
    {
        var extra = (Env("FAKE_CLI_ENV") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return RecordedVariables.Concat(extra).Distinct().ToDictionary(n => n, Env);
    }

    private static string? Env(string name) => Environment.GetEnvironmentVariable(name);

    /// <summary>Appends records to FAKE_CLI_LOG (nothing when unset); safe with several fakes writing at once.</summary>
    private sealed class Log(string? path, string cli)
    {
        private readonly Lock gate = new();

        public void Write(FakeCliRecord record)
        {
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            var full = record with
            {
                Cli = cli,
                Cwd = Environment.CurrentDirectory,
                Pid = Environment.ProcessId,
                Time = DateTimeOffset.UtcNow,
            };
            var bytes = JsonSerializer.SerializeToUtf8Bytes(full, FakeCliRecord.Json).Append((byte)'\n').ToArray();
            lock (gate)
            {
                for (var attempt = 0; ; attempt++)
                {
                    try
                    {
                        // Exclusive between processes: on Unix FileMode.Append seeks to the end once at open (no O_APPEND),
                        // so two fakes appending at once (claude and copilot --version under `team up`) overwrite each other.
                        using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.None);
                        stream.Write(bytes);
                        return;
                    }
                    catch (IOException) when (attempt < 1000)
                    {
                        Thread.Sleep(10);
                    }
                }
            }
        }
    }
}
