using AgentTeam.Cli.Commands;
using AgentTeam.Cli.Runner;
using AgentTeam.Runner;

namespace AgentTeam.Cli.Console.Model;

/// <summary>
/// 006 T032: the agent view's log, as `team logs -f` reads it (T-17's <see cref="RunnerLog"/> and
/// <see cref="RunnerEventText"/>, the adapter's CLI line description): the last turn, then what is appended, across
/// rotations. Keeps the newest <see cref="MaxLines"/> raw lines; every line shown is escaped on one line.
/// </summary>
public sealed class AgentLog(RunnerFiles files, int turns = 1)
{
    public const int MaxLines = 2000;

    private readonly RunnerLog log = new(files);
    private readonly List<string> lines = [];
    private readonly List<Activity> activities = [];
    private ActivityReader reader = new();
    private Func<string, string?>? describeCli;
    private bool started;

    /// <summary>The lines as the project screen shows them (T-41). Each line is read once, when it arrives.</summary>
    public IReadOnlyList<Activity> Activities => activities;

    /// <summary>Reads what is new (the last turns the first time); true if lines were added.</summary>
    public bool Poll()
    {
        if (describeCli is null && (describeCli = DescribeCli()) is not null)
        {
            // The CLI is known only now: what was read before gets its wording too.
            reader = new ActivityReader();
            activities.Clear();
            Read(lines);
        }
        var added = started ? log.ReadNew() : log.ReadLastTurns(turns);
        started = true;
        lines.AddRange(added);
        if (lines.Count > MaxLines)
        {
            lines.RemoveRange(0, lines.Count - MaxLines);
        }
        Read(added.Count > MaxLines ? added.Skip(added.Count - MaxLines) : added);
        if (activities.Count > MaxLines)
        {
            activities.RemoveRange(0, activities.Count - MaxLines);
        }
        return added.Count > 0;
    }

    /// <summary>The newest <paramref name="count"/> recorded JSON lines, escaped, each cut to <paramref name="width"/> characters.</summary>
    public IReadOnlyList<string> RawTail(int count, int width) =>
        [.. lines.TakeLast(count).Select(l => ConsoleText.SafeOneLine(l.Length > width ? l[..width] : l))];

    private void Read(IEnumerable<string> added) =>
        activities.AddRange(added.Select(l => reader.Read(l, describeCli)).OfType<Activity>());

    /// <summary>Readable lines (as `team logs`), or with <paramref name="raw"/> the recorded JSON lines; all escaped.</summary>
    public IReadOnlyList<string> Lines(bool raw) => raw
        ? [.. lines.Select(ConsoleText.SafeOneLine)]
        : [.. lines.Select(l => RunnerEventText.Format(l, describeCli)).OfType<string>().Select(ConsoleText.SafeOneLine)];

    private Func<string, string?>? DescribeCli()
    {
        try
        {
            return LogsCommand.DescribeCli(files);
        }
        catch (RunnerException)
        {
            return null; // unreadable state: plain one-line CLI output until it can be read
        }
    }
}
