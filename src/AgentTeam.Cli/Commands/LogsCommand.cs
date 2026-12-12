using System.CommandLine;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>`team logs &lt;name&gt; [-f] [--raw] [--turns n]` (specs/005 contracts/cli.md, FR-019): the runner's log, readable.</summary>
public static class LogsCommand
{
    public static Command Build(CommandFactory f)
    {
        var name = new Argument<string>("name") { Description = "Agent whose runner log to show" };
        var follow = new Option<bool>("--follow", "-f") { Description = "Keep printing new lines until Ctrl+C" };
        var raw = new Option<bool>("--raw") { Description = "Print the recorded JSON lines (full CLI arguments and output)" };
        var turns = new Option<int>("--turns") { Description = "How many of the last turns to show (default 1)", DefaultValueFactory = _ => 1 };
        var command = f.Create("logs", "Show an agent's runner log: events and each turn's CLI output, one readable line each", async (ctx, ct) =>
        {
            var count = ctx.Parse.GetValue(turns);
            if (count < 1)
            {
                throw new CliException(ErrorCodes.ValidationError, "--turns must be at least 1.", new() { ["field"] = "turns" });
            }
            var agent = ctx.Parse.GetValue(name)!;
            // HOTFIX-005: an agent reads its own runner log only.
            if (Config.Identity.InAgentSession(ctx.Env) && !string.Equals(agent.Trim(), ctx.Agent, StringComparison.OrdinalIgnoreCase))
            {
                ctx.RefuseInsideAgentSession($"logs {agent}", "an agent reads only its own log");
            }
            var project = await ctx.ResolveProjectAsync(ct);
            RunnerFiles files;
            try
            {
                files = RunnerFiles.For(ctx.Env.DataDirectory, project.Id, agent, ctx.Env.Time);
            }
            catch (ArgumentException ex)
            {
                throw new CliException(ErrorCodes.ValidationError, ex.Message, new() { ["field"] = "name" });
            }
            var cli = files.ReadState()?.Cli ?? files.ReadAgent()?.Agent.Cli;
            if (cli is null && files.LogFiles().Count == 0)
            {
                throw new CliException(ErrorCodes.AgentNotFound,
                    $"No runner for '{agent}' in project '{project.Name}': start one with `team up {agent}`.", new() { ["agent"] = agent });
            }
            var printer = new LogPrinter(ctx, cli is null ? null : Adapters.Find(cli), ctx.Parse.GetValue(raw));

            var lines = new List<string>();
            foreach (var path in files.LogFiles().Where(p => p != files.LogPath))
            {
                lines.AddRange(ReadLines(path));
            }
            var tail = new LogTail(files.LogPath);
            lines.AddRange(tail.ReadNew());
            foreach (var line in LastTurns(lines, count))
            {
                printer.Print(line);
            }
            if (!ctx.Parse.GetValue(follow))
            {
                return 0;
            }
            try
            {
                while (true)
                {
                    await Task.Delay(ctx.Env.PollInterval, ctx.Env.Time, ct);
                    foreach (var line in tail.ReadNew())
                    {
                        printer.Print(line);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return 0;
            }
        });
        command.Add(name);
        command.Add(follow);
        command.Add(raw);
        command.Add(turns);
        return command;
    }

    /// <summary>The lines from the start of the last <paramref name="count"/> turns; all of them when there is no turn.</summary>
    static IEnumerable<string> LastTurns(List<string> lines, int count)
    {
        var starts = new List<int>();
        for (var i = 0; i < lines.Count; i++)
        {
            if (Parse(lines[i]) is { } o && (string?)o["kind"] == "runner" && (string?)o["event"] == "turn_start")
            {
                starts.Add(i);
            }
        }
        var from = starts.Count == 0 ? 0 : starts[Math.Max(0, starts.Count - count)];
        return lines.Skip(from);
    }

    static IEnumerable<string> ReadLines(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToList();
        }
        catch (FileNotFoundException)
        {
            return [];
        }
    }

    internal static JsonObject? Parse(string line)
    {
        try
        {
            return JsonNode.Parse(line) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Reads the complete lines appended to log.jsonl since the last call; starts over when the file is rotated.</summary>
    sealed class LogTail(string path)
    {
        long offset;
        string? firstLine;

        public IReadOnlyList<string> ReadNew()
        {
            FileStream stream;
            try
            {
                stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                offset = 0;
                firstLine = null;
                return [];
            }
            using (stream)
            {
                var first = FirstLine(stream);
                // A shorter file or a different first line: log.jsonl was rotated, read the new one from the start.
                if (stream.Length < offset || (firstLine is not null && first != firstLine))
                {
                    offset = 0;
                }
                firstLine = first;
                stream.Position = offset;
                var bytes = new byte[stream.Length - offset];
                stream.ReadExactly(bytes);
                var end = Array.LastIndexOf(bytes, (byte)'\n');
                if (end < 0)
                {
                    return [];
                }
                offset += end + 1;
                return Encoding.UTF8.GetString(bytes, 0, end).Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .Select(l => l.TrimEnd('\r')).ToList();
            }
        }

        static string? FirstLine(FileStream stream)
        {
            stream.Position = 0;
            var buffer = new byte[Math.Min(stream.Length, 4096)];
            stream.ReadExactly(buffer);
            var end = Array.IndexOf(buffer, (byte)'\n');
            return end < 0 ? null : Encoding.UTF8.GetString(buffer, 0, end);
        }
    }

    /// <summary>One log line as text: `HH:mm:ss  &lt;what happened&gt;` (local time), or the JSON with --raw.</summary>
    sealed class LogPrinter(CommandContext ctx, ICliAdapter? adapter, bool raw)
    {
        /// <summary>Harmless notices a CLI prints on every turn: hidden from the readable view, kept by --raw.</summary>
        static readonly string[] Notices =
        [
            // Copilot, when the agent's folder is not a trusted folder (T082).
            "Skipped workspace MCP servers",
        ];

        static bool IsNotice(string line) => Notices.Any(n => line.Contains(n, StringComparison.Ordinal));

        public void Print(string line)
        {
            if (raw)
            {
                ctx.Printer.Line(line);
                return;
            }
            if (Parse(line) is not { } entry || Describe(entry) is not { } text)
            {
                return;
            }
            var at = DateTimeOffset.TryParse((string?)entry["ts"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var ts)
                ? ts.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture)
                : "--:--:--";
            ctx.Printer.Line($"{at}  {text}");
        }

        string? Describe(JsonObject entry)
        {
            switch ((string?)entry["kind"])
            {
                case "cli":
                    return entry["line"] is JsonValue v && v.TryGetValue<string>(out var cliLine) && !IsNotice(cliLine)
                        ? adapter is null ? AdapterText.OneLine(cliLine) : adapter.Describe(cliLine)
                        : null;
                case "cli_err":
                    return entry["line"] is JsonValue e && e.TryGetValue<string>(out var errLine) && !string.IsNullOrWhiteSpace(errLine)
                        && !IsNotice(errLine)
                        ? $"stderr: {AdapterText.OneLine(errLine)}"
                        : null;
                case "runner":
                    return DescribeEvent(entry);
                default:
                    return null;
            }
        }

        static string DescribeEvent(JsonObject entry)
        {
            var name = AdapterText.OneLine(entry["event"] is JsonValue ev && ev.TryGetValue<string>(out var n) ? n : "event");
            switch (name)
            {
                case "turn_start":
                    var messages = entry["messages"] is JsonArray m ? m.Count : 0;
                    return $"turn {Text(entry["turn"])} started ({messages.ToString(CultureInfo.InvariantCulture)} message{(messages == 1 ? "" : "s")})";
                case "turn_end":
                    var seconds = entry["durationMs"] is JsonValue d && d.TryGetValue<long>(out var ms)
                        ? $", {(ms / 1000.0).ToString("0.0", CultureInfo.InvariantCulture)} s"
                        : "";
                    return $"turn {Text(entry["turn"])} ended: {Text(entry["outcome"])}, exit {Text(entry["exitCode"])}{seconds}";
                default:
                    var fields = entry.Where(p => p.Key is not ("ts" or "kind" or "event")).Select(p => $"{AdapterText.OneLine(p.Key)}={Text(p.Value)}");
                    return string.Join(' ', new[] { name }.Concat(fields));
            }
        }

        static string Text(JsonNode? node) => node switch
        {
            null => "?",
            JsonValue v when v.TryGetValue<string>(out var s) => AdapterText.OneLine(s),
            _ => AdapterText.OneLine(node.ToJsonString()),
        };
    }
}
