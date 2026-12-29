using System.Globalization;
using AgentTeam.Cli.Console.Model;
using Terminal.Gui.App;
using Terminal.Gui.Input;

namespace AgentTeam.Cli.Console.Views;

/// <summary>T-41: a project's messages and (010) the answers to permission requests, one line each, newest last; ↑/↓ select one, Enter opens it, `f` or Esc go back.</summary>
public sealed class FeedView(IApplication app, ConsoleModel model, TimeProvider time, ScreenActions actions)
    : ProjectScreen(app, model, time, actions)
{
    private readonly TailSelection selection = new();

    /// <summary>The project this screen was built for (the model may already name the next view).</summary>
    private string ProjectId { get; } = ((ConsoleView.Feed)model.View).ProjectId;

    protected override string Hints => "↑/↓ message · ↵ full text · m message · d directive · f/Esc back · ? help · q quit";

    protected override string ScreenTitle => ProjectTitle(ProjectId);

    private IReadOnlyList<FeedEntry> entries = [];

    private List<string> Keys => [.. entries.Select(e => e.Key)];

    protected override void BeforeRender() =>
        entries = Model.Find(ProjectId) is { } project ? LeadAnswers.Feed(project.Snapshot) : [];

    protected override bool OnKey(Key key)
    {
        if (key == Key.CursorUp || key == Key.CursorDown)
        {
            selection.Move(Keys, key == Key.CursorDown ? 1 : -1);
            return true;
        }
        if (key == Key.Enter)
        {
            if (entries.Count > 0)
            {
                var entry = entries[selection.Index(Keys)];
                Actions.Dialogs?.ShowText(entry.Title(), entry.Full());
            }
            return true;
        }
        if (key == new Key('f'))
        {
            Go(new ConsoleView.Project(ProjectId, ProjectPane.Agents));
            return true;
        }
        return false;
    }

    protected override IReadOnlyList<StyledLine> RenderLines(int width, int height)
    {
        if (Model.Find(ProjectId)?.Snapshot is not { } snapshot)
        {
            return [];
        }
        var title = snapshot.FeedHidden > 0 ? $"FEED ({snapshot.FeedHidden.ToString(CultureInfo.InvariantCulture)} more)" : "FEED";
        var lines = new List<StyledLine> { StyledLine.Of(TextFit.Fit(title, width), Tone.Bold) };
        if (entries.Count == 0)
        {
            lines.Add(StyledLine.Of(TextFit.Fit("No messages yet.", width), Tone.Dim));
            return lines;
        }
        var rows = Math.Max(0, height - 1);
        var selected = selection.Index(Keys);
        var from = TailSelection.First(entries.Count, selected, rows);
        lines.AddRange(entries.Skip(from).Take(rows).Select((e, i) =>
            StyledLine.Of(from + i == selected ? "> " : "  ", Tone.Bold)
                .Add(e.At.ToLocalTime().ToString("HH:mm ", CultureInfo.InvariantCulture), Tone.Dim)
                .AddFit(e.Text(), width, e.IsAnswer ? Tone.Bold : Tone.Normal)));
        return lines;
    }
}

/// <summary>
/// The selected line of a list that grows at the end: by key; with none chosen it is the newest, and follows it.
/// </summary>
public sealed class TailSelection
{
    private string? key;

    /// <summary>The selected index; the oldest line when the chosen one was trimmed; -1 for an empty list.</summary>
    public int Index(IReadOnlyList<string> keys) =>
        key is null ? keys.Count - 1 : Math.Max(keys.Count > 0 ? 0 : -1, keys.ToList().IndexOf(key));

    public void Move(IReadOnlyList<string> keys, int step)
    {
        var to = Math.Clamp(Index(keys) + step, 0, Math.Max(0, keys.Count - 1));
        key = to < keys.Count - 1 ? keys[to] : null;
    }

    /// <summary>The first line shown: the newest ones, or from the selected one when it is above them.</summary>
    public static int First(int count, int selected, int rows) => Math.Max(0, Math.Min(selected, count - rows));
}
