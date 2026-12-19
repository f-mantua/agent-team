using System.Text;
using AgentTeam.Cli.Commands;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Runner;
using AgentTeam.Runner;

namespace AgentTeam.Cli.Console;

/// <summary>What a command run by the console printed and its exit code (0 = ok).</summary>
public sealed record PaletteResult(int ExitCode, string Output)
{
    public bool Ok => ExitCode == 0;

    /// <summary>The result as the status line shows it: the output on one line, or a short note when there is none.</summary>
    public ActionResult ToAction()
    {
        var lines = Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var text = lines.Length > 0 ? string.Join(" | ", lines) : Ok ? "Done." : $"Failed (exit code {ExitCode}).";
        return new(Ok, text);
    }
}

/// <summary>
/// The console's command line (006 contracts/cli.md "Palette rules", FR-009 to FR-011): every `team` command runs
/// in-process through <see cref="CliApp.RunAsync"/> as human, in the selected project's folder, with its output
/// captured; the commands that make no sense inside the console are refused before anything runs.
/// </summary>
public sealed class Palette(CliEnvironment env)
{
    private static readonly string[] Forbidden = ["--project", "--server", "--as"];

    private static readonly Dictionary<string, string> RefusedCommands = new(StringComparer.Ordinal)
    {
        ["serve"] = "run it in a terminal of its own",
        ["run-agent"] = "run it in a terminal of its own",
        ["permit"] = "run it in a terminal of its own",
        ["console"] = "you are in it",
        ["attach"] = "select the agent and press Enter",
    };

    private static readonly string[] SessionVariables =
        [CliEnvironment.AgentVariable, Identity.RunnerVariable, CliEnvironment.ProjectVariable, CliEnvironment.ServerVariable];

    /// <summary>Splits a typed line into arguments: spaces separate, "double" or 'single' quotes group, \" and \\ escape inside double quotes.</summary>
    /// <exception cref="FormatException">An empty line or an unbalanced quote (the message is shown as the error).</exception>
    public static IReadOnlyList<string> SplitCommandLine(string line)
    {
        var args = new List<string>();
        var current = new StringBuilder();
        var started = false;
        char? quote = null;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quote is { } q)
            {
                if (c == q)
                {
                    quote = null;
                }
                else if (q == '"' && c == '\\' && i + 1 < line.Length && line[i + 1] is '"' or '\\')
                {
                    current.Append(line[++i]);
                }
                else
                {
                    current.Append(c);
                }
            }
            else if (c is '"' or '\'')
            {
                quote = c;
                started = true;
            }
            else if (char.IsWhiteSpace(c))
            {
                if (started || current.Length > 0)
                {
                    args.Add(current.ToString());
                    current.Clear();
                    started = false;
                }
            }
            else
            {
                current.Append(c);
            }
        }
        if (quote is { } open)
        {
            throw new FormatException($"Unbalanced quote: add a closing {open} (the line is not run).");
        }
        if (started || current.Length > 0)
        {
            args.Add(current.ToString());
        }
        if (args.Count > 0 && args[0] == "team")
        {
            args.RemoveAt(0); // `team board` and `board` are the same here
        }
        return args.Count == 0 ? throw new FormatException("Type a team command, for example `board` or `task add \"Login form\" --assign dev-1`.") : args;
    }

    /// <summary>Why the console does not run these arguments (with the hint), or null if it does.</summary>
    public static string? Rejection(IReadOnlyList<string> args)
    {
        foreach (var arg in args)
        {
            foreach (var option in Forbidden)
            {
                if (arg == option || arg.StartsWith(option + "=", StringComparison.Ordinal))
                {
                    return $"{option} is not available in the console: switch project with `p`; commands run as human.";
                }
            }
        }
        var command = args.FirstOrDefault(a => !a.StartsWith('-'));
        return command is not null && RefusedCommands.TryGetValue(command, out var hint)
            ? $"{command} is not available in the console: {hint}."
            : null;
    }

    /// <summary>
    /// The question to ask before running these arguments, or null (FR-011, R5): `up` and `restart` of an agent whose
    /// permissions got wider (the same check as the commands), and `stop --now`.
    /// </summary>
    public string? Confirmation(KnownProject project, IReadOnlyList<string> args) => Ask(project, args).Question;

    /// <summary>The question and, for up/restart, the fingerprints of what it shows: one snapshot, what the approval binds to.</summary>
    private (string? Question, List<string> Fingerprints) Ask(KnownProject project, IReadOnlyList<string> args)
    {
        var at = args.ToList().FindIndex(a => !a.StartsWith('-'));
        if (at < 0)
        {
            return (null, []);
        }
        var names = args.Skip(at + 1).Where(a => !a.StartsWith('-')).ToList();
        switch (args[at])
        {
            case "stop" when args.Contains("--now"):
                return ($"Stop {(names.Count > 0 ? string.Join(", ", names) : "all runners")} now? The turn in progress is interrupted.", []);
            case "up" or "restart" when !args.Contains("--accept-wider") && !args.Contains("--approved"):
                var (lines, fingerprints) = WiderLines(project, args[at], names);
                return (lines.Count == 0 ? null : "Start with wider permissions? " + string.Join("; ", lines), fingerprints);
            default:
                return (null, []);
        }
    }

    /// <summary>
    /// <paramref name="args"/> as run once the human said yes: `up` and `restart` get `--approved &lt;fingerprint&gt;` for each
    /// agent whose wider permissions were shown (the agent and the lines as the question showed them), so the command
    /// refuses an agent that agents.json changed after the question. An agent not listed is refused, not asked about.
    /// </summary>
    public static IReadOnlyList<string> Approved(IReadOnlyList<string> args, IReadOnlyList<string> fingerprints) =>
        [.. args, .. fingerprints.SelectMany(fp => new[] { "--approved", fp })];

    /// <summary>
    /// Runs the arguments (<see cref="Rejection"/> first). When <see cref="Confirmation"/> has a question, <paramref name="confirm"/>
    /// answers it: no → nothing runs; yes → the command runs with that "y" as its input on a terminal, as if typed.
    /// </summary>
    public async Task<PaletteResult> RunAsync(KnownProject project, IReadOnlyList<string> args, Func<string, Task<bool>> confirm,
        CancellationToken ct)
    {
        if (Rejection(args) is { } rejected)
        {
            return new(2, rejected);
        }
        if (Ask(project, args) is ({ } question, var fingerprints))
        {
            if (!await confirm(question))
            {
                return new(1, "Cancelled: nothing was run.");
            }
            // The approval is bound to what was shown: the command checks every agent it starts against these fingerprints.
            args = Approved(args, fingerprints);
        }
        var variables = env.Variables.Where(v => !SessionVariables.Contains(v.Key, StringComparer.Ordinal))
            .ToDictionary(v => v.Key, v => v.Value, StringComparer.Ordinal);
        variables[CliEnvironment.ProjectVariable] = project.ProjectId;
        variables[CliEnvironment.ServerVariable] = project.Server;
        using var output = new StringWriter();
        var writer = TextWriter.Synchronized(output);
        var run = env with
        {
            CurrentDirectory = project.Folder,
            Variables = variables,
            Out = writer,
            Error = writer,
            In = TextReader.Null,
            InputIsTerminal = false,
            OutputIsTerminal = false,
        };
        try
        {
            var code = await CliApp.RunAsync([.. args], run, ct);
            return new(code, output.ToString().TrimEnd());
        }
        catch (OperationCanceledException)
        {
            return new(1, (output.ToString().TrimEnd() + "\nCancelled.").TrimStart());
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            return new(1, ex.Message);
        }
    }

    private (List<string> Lines, List<string> Fingerprints) WiderLines(KnownProject project, string command, List<string> names)
    {
        var lines = new List<string>();
        var fingerprints = new List<string>();
        IReadOnlyList<AgentSpec> agents;
        try
        {
            agents = AgentsFile.Load(project.Folder);
        }
        catch (Exception ex) when (ex is CliException or IOException)
        {
            return (lines, fingerprints); // the command itself reports a missing or invalid agents.json
        }
        foreach (var agent in agents.Where(a => names.Count == 0 || names.Contains(a.Name, StringComparer.Ordinal)))
        {
            RunnerFiles files;
            try
            {
                files = RunnerFiles.For(env.DataDirectory, project.ProjectId, agent.Name, env.Time);
            }
            catch (ArgumentException)
            {
                continue;
            }
            if (command == "up" && files.IsRunnerLocked())
            {
                continue; // already running: up leaves it as it is
            }
            RunnerState? state;
            try
            {
                state = files.ReadState();
            }
            catch (RunnerException)
            {
                continue;
            }
            var changes = WiderPermissions.ForStart(state, project.Folder, agent);
            lines.AddRange(changes.Select(change => $"{agent.Name}: {change}"));
            // Every agent the command will start, also one with nothing wider: the approval is for this very set.
            fingerprints.Add(WiderPermissions.Fingerprint(agent, changes));
        }
        return (lines, fingerprints);
    }
}
