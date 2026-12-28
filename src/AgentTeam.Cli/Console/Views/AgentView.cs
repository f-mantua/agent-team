using System.Globalization;
using AgentTeam.Cli.Console.Model;
using Terminal.Gui.App;
using Terminal.Gui.Input;

namespace AgentTeam.Cli.Console.Views;

/// <summary>
/// 006 T033, T-41: one agent's live activity over the whole width (or the raw JSON lines with `r`), read again at each
/// refresh (every poll, 500 ms), so new lines show within 1 s. ↑/↓ select a line, Enter opens its full text.
/// </summary>
public sealed class AgentView(IApplication app, ConsoleModel model, TimeProvider time, ScreenActions actions)
    : ProjectScreen(app, model, time, actions)
{
    private readonly TailSelection selection = new();
    private IReadOnlyList<Activity> activity = [];
    private AgentLog? log;

    /// <summary>The agent this screen was built for (the model may already name the next view).</summary>
    private ConsoleView.Agent Opened { get; } = (ConsoleView.Agent)model.View;

    private bool Raw => Model.View is ConsoleView.Agent { Raw: true };

    protected override string? SelectedAgent => Opened.AgentName;

    protected override string Hints =>
        "↑/↓ line · ↵ full text · 1-9/Tab agent · r raw · a attach · s/x/R start/stop/restart · m message · d directive · Esc back · ? help · q quit";

    protected override string ScreenTitle => ProjectTitle(Opened.ProjectId);

    protected override void BeforeRender()
    {
        log ??= Actions.OpenLog?.Invoke(Opened.ProjectId, Opened.AgentName);
        log?.Poll();
        if (Model.Find(Opened.ProjectId) is { } project)
        {
            // Going back to the project finds this agent selected.
            Model.Selection.Reconcile(ConsoleModel.AgentList(Opened.ProjectId), [.. project.Snapshot.Runners.Select(r => r.Agent)]);
            Model.Selection.Set(ConsoleModel.AgentList(Opened.ProjectId), Opened.AgentName);
            activity = ActivityOf(project, Opened.AgentName, log);
        }
    }

    protected override bool OnKey(Key key)
    {
        if (PickAgent(Opened.ProjectId, key) is { } handled)
        {
            if (Model.Selection.Get(ConsoleModel.AgentList(Opened.ProjectId)) is { } agent && agent != Opened.AgentName)
            {
                Go(new ConsoleView.Agent(Opened.ProjectId, agent, Raw));
            }
            return handled;
        }
        if (key == new Key('r'))
        {
            Model.RawActivity = !Raw;
            Model.View = Opened with { Raw = !Raw }; // same screen, same log
            return true;
        }
        if (key == Key.CursorUp || key == Key.CursorDown)
        {
            selection.Move(Keys, key == Key.CursorDown ? 1 : -1);
            return true;
        }
        if (key == Key.Enter)
        {
            if (!Raw && activity.Count > 0)
            {
                Actions.Dialogs?.ShowText(Opened.AgentName, activity[selection.Index(Keys)].Full());
            }
            return true;
        }
        return false;
    }

    private List<string> Keys => [.. activity.Select(a => a.Key)];

    protected override IReadOnlyList<StyledLine> RenderLines(int width, int height)
    {
        if (Model.Find(Opened.ProjectId) is not { } project)
        {
            return [];
        }
        var runner = project.Snapshot.Runners.FirstOrDefault(r => r.Agent == Opened.AgentName);
        var lines = new List<StyledLine>
        {
            runner is null ? StyledLine.Of(TextFit.Fit(Safe(Opened.AgentName) + (Raw ? " (raw)" : ""), width), Tone.Bold) : AgentHeader(project.Snapshot, runner, width, Raw),
        };
        if (runner is not null && LastTurnLine(runner) is { Length: > 0 } turn)
        {
            lines.Add(StyledLine.Of(TextFit.Fit(turn, width), Tone.Dim));
        }
        var rows = Math.Max(0, height - lines.Count);
        if (Raw)
        {
            lines.AddRange((log?.RawTail(rows, width) ?? []).Select(l => StyledLine.Of(TextFit.Fit(l, width))));
            return lines;
        }
        if (activity.Count == 0)
        {
            lines.AddRange(TextFit.Wrap(NoActivity, width).Take(rows).Select(l => StyledLine.Of(l, Tone.Dim)));
            return lines;
        }
        var selected = selection.Index(Keys);
        var from = TailSelection.First(activity.Count, selected, rows);
        lines.AddRange(activity.Skip(from).Take(rows).Select((a, i) =>
            StyledLine.Of(from + i == selected ? "> " : "  ", Tone.Bold).Add(ActivityLine(a, width - 2))));
        return lines;
    }

    /// <summary>`last turn ok 09:58 · ≈$0.42 · queued 2`: what is known of it.</summary>
    private static string LastTurnLine(RunnerView runner)
    {
        var parts = new List<string>();
        if (runner.LastTurn is { } last)
        {
            var at = (last.EndedAt ?? last.StartedAt).ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
            parts.Add($"last turn {(last.Outcome is { } o ? o.ToString().ToLowerInvariant() : "running")} {at}");
            if (last.CostUsd is { } cost)
            {
                // An estimate at API prices, not a charge.
                parts.Add("≈$" + cost.ToString("0.00", CultureInfo.InvariantCulture));
            }
        }
        if (runner.Queued > 0)
        {
            parts.Add("queued " + runner.Queued.ToString(CultureInfo.InvariantCulture));
        }
        return string.Join(" · ", parts);
    }
}
