using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentTeam.Cli.Runner;

/// <summary>
/// Reads a runner's log (log.1.jsonl then log.jsonl, specs/005 contracts/runner.md): the last turns, then the lines
/// appended since (T-17: extracted from LogsCommand). One instance keeps its place in log.jsonl across rotations.
/// </summary>
public sealed class RunnerLog(RunnerFiles files)
{
    private readonly LogTail tail = new(files.LogPath);

    /// <summary>The lines from the start of the last <paramref name="count"/> turns, rotated file included.</summary>
    public IReadOnlyList<string> ReadLastTurns(int count)
    {
        var lines = new List<string>();
        foreach (var path in files.LogFiles().Where(p => p != files.LogPath))
        {
            lines.AddRange(ReadLines(path));
        }
        lines.AddRange(tail.ReadNew());
        return LastTurns(lines, count);
    }

    /// <summary>The complete lines appended to log.jsonl since the last read; from the start of a rotated file.</summary>
    public IReadOnlyList<string> ReadNew() => tail.ReadNew();

    /// <summary>The lines from the start of the last <paramref name="count"/> turns; all of them when there is no turn.</summary>
    public static IReadOnlyList<string> LastTurns(IReadOnlyList<string> lines, int count)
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
        return lines.Skip(from).ToList();
    }

    /// <summary>A log line as a JSON object; null when it is not one.</summary>
    public static JsonObject? Parse(string line)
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

    private static List<string> ReadLines(string path)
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

    /// <summary>Reads the complete lines appended to log.jsonl since the last call; starts over when the file is rotated.</summary>
    private sealed class LogTail(string path)
    {
        private long offset;
        private string? firstLine;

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

        private static string? FirstLine(FileStream stream)
        {
            stream.Position = 0;
            var buffer = new byte[Math.Min(stream.Length, 4096)];
            stream.ReadExactly(buffer);
            var end = Array.IndexOf(buffer, (byte)'\n');
            return end < 0 ? null : Encoding.UTF8.GetString(buffer, 0, end);
        }
    }
}
