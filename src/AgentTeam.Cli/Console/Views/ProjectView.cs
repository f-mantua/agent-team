using System.Globalization;
using System.Text;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Contracts;
using Terminal.Gui.App;
using Terminal.Gui.Input;

namespace AgentTeam.Cli.Console.Views;

/// <summary>
/// 006 T033: one project (contracts/console-ui.md): agents (state, last turn outcome and time, estimated cost `≈$`,
/// queued), the board columns todo · doing · review · done · blocked, and the live feed (newest last, "N more").
/// ↑/↓ select an agent, `l` its log, Enter attaches.
/// </summary>
public sealed class ProjectView(IApplication app, ConsoleModel model, TimeProvider time, ScreenActions actions)
    : ConsoleScreen(app, model, time, actions)
{
    private const int ColumnWidth = 22;
    private const int CardsPerColumn = 8;
    private const int FeedLines = 10;

    private static readonly TaskState[] Columns = [TaskState.Todo, TaskState.Doing, TaskState.Review, TaskState.Done, TaskState.Blocked];

    /// <summary>The project this screen was built for (the model may already name the next view).</summary>
    private string ProjectId { get; } = ((ConsoleView.Project)model.View).ProjectId;

    private string AgentList => $"project:{ProjectId}:agents";

    protected override string? SelectedAgent => Model.Selection.Get(AgentList);

    protected override string Hints => "↑/↓ agent · Enter attach · l log · s/x/R run · m/d/t send · : palette · ? help · q quit";

    protected override void BeforeRender()
    {
        if (Model.Find(ProjectId) is { } project)
        {
            Model.Selection.Reconcile(AgentList, [.. project.Snapshot.Runners.Select(r => r.Agent)]);
        }
    }

    protected override bool OnKey(Key key)
    {
        if (Model.Find(ProjectId) is not { } project)
        {
            return false;
        }
        var agents = project.Snapshot.Runners.Select(r => r.Agent).ToList();
        var selected = Model.Selection.Get(AgentList);
        if (key == Key.CursorDown || key == Key.CursorUp)
        {
            if (agents.Count > 0)
            {
                var at = Math.Max(0, agents.IndexOf(selected ?? agents[0]));
                Model.Selection.Set(AgentList, agents[Math.Clamp(at + (key == Key.CursorDown ? 1 : -1), 0, agents.Count - 1)]);
            }
            return true;
        }
        if (key == Key.Enter && selected is not null)
        {
            Actions.Attach?.Invoke(ProjectId, selected);
            return true;
        }
        if (key == new Key('l') && selected is not null)
        {
            Go(new ConsoleView.Agent(ProjectId, selected, Raw: false));
            return true;
        }
        return false;
    }

    protected override string Render()
    {
        if (Model.Find(ProjectId) is not { } project)
        {
            return "";
        }
        var snapshot = project.Snapshot;
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"{Safe(project.Known.Name)}  {StateLabel(snapshot)}");
        text.AppendLine();
        text.AppendLine("Agents");
        var selected = Model.Selection.Get(AgentList);
        foreach (var runner in snapshot.Runners)
        {
            text.AppendLine((runner.Agent == selected ? "> " : "  ") + AgentLine(runner));
        }
        if (snapshot.Runners.Count == 0)
        {
            text.AppendLine("  no agents in .team/agents.json");
        }
        text.AppendLine();
        text.AppendLine("Board");
        if (SingleColumn)
        {
            AppendStacked(text, snapshot.Board?.Tasks ?? []);
        }
        else
        {
            AppendColumns(text, snapshot.Board?.Tasks ?? []);
        }
        text.AppendLine();
        text.AppendLine(snapshot.FeedHidden > 0
            ? string.Create(CultureInfo.InvariantCulture, $"Feed ({snapshot.FeedHidden} more)")
            : "Feed");
        foreach (var message in snapshot.Feed.TakeLast(FeedLines))
        {
            var at = message.CreatedAt.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
            text.AppendLine(CultureInfo.InvariantCulture,
                $"  {at}  {Safe(message.From)} → {Safe(string.Join(",", message.To))}: {Safe(message.Body)}");
        }
        return text.ToString().TrimEnd();
    }

    private static string AgentLine(RunnerView runner)
    {
        var parts = new List<string> { $"{Safe(runner.Agent)} [{runner.Status.Label}]" };
        if (runner.LastTurn is { } last)
        {
            var at = (last.EndedAt ?? last.StartedAt).ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
            parts.Add($"last {(last.Outcome is { } o ? o.ToString().ToLowerInvariant() : "running")} {at}");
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
        return string.Join("  ", parts);
    }

    private static void AppendColumns(StringBuilder text, IReadOnlyList<BoardTaskDto> tasks)
    {
        var columns = Columns.Select(state => tasks.Where(t => t.Status == state).ToList()).ToList();
        text.AppendLine("  " + string.Concat(Columns.Select((state, i) =>
            Cell($"{state.ToString().ToLowerInvariant()} ({columns[i].Count.ToString(CultureInfo.InvariantCulture)})"))));
        var rows = Math.Min(CardsPerColumn, columns.Max(c => c.Count));
        for (var row = 0; row < rows; row++)
        {
            text.AppendLine("  " + string.Concat(columns.Select(c => Cell(row < c.Count ? $"{c[row].Number} {c[row].Title}" : ""))).TrimEnd());
        }
    }

    /// <summary>Small terminals: the columns one under the other, a few cards each.</summary>
    private static void AppendStacked(StringBuilder text, IReadOnlyList<BoardTaskDto> tasks)
    {
        foreach (var state in Columns)
        {
            var cards = tasks.Where(t => t.Status == state).ToList();
            text.AppendLine(CultureInfo.InvariantCulture, $"  {state.ToString().ToLowerInvariant()} ({cards.Count})");
            foreach (var card in cards.Take(3))
            {
                text.AppendLine($"    {Safe(card.Number)} {Safe(card.Title)}");
            }
            if (cards.Count > 3)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"    … {cards.Count - 3} more");
            }
        }
    }

    private static string Cell(string value)
    {
        var safe = Safe(value);
        return safe.Length >= ColumnWidth ? safe[..(ColumnWidth - 2)] + "… " : safe.PadRight(ColumnWidth);
    }
}
