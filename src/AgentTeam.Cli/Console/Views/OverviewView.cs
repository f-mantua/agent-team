using System.Globalization;
using System.Text;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console.Model;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace AgentTeam.Cli.Console.Views;

/// <summary>
/// 006 T024: the all-projects overview (contracts/console-ui.md): pending questions of every project on top, then one
/// block per project with its agents' state badges; y/n answer the selected question, ↑/↓ select, ? help. Built from
/// <see cref="ConsoleModel"/> on each <see cref="Refresh"/>; keys come from the application-level handler
/// (<see cref="HandleKey"/>, research R1). UI thread only.
/// </summary>
public sealed class OverviewView : Window
{
    public const string QuestionList = "overview.questions";
    public const string NoProjects = "No projects yet.";
    public static readonly TimeSpan StatusDuration = TimeSpan.FromSeconds(5);

    public const string HelpText =
        "Keys\n" +
        "  y / n  answer the selected permission question yes / no\n" +
        "  ↑ / ↓  select a question\n" +
        "  ?      show or hide this help\n" +
        "  q  quit";

    private readonly IApplication app;
    private readonly ConsoleModel model;
    private readonly TimeProvider time;
    private readonly Func<PendingQuestion, bool, Task<ActionResult>> answer;
    private readonly Label content = new() { X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill(1) };
    private readonly Label status = new() { X = 0, Y = Pos.AnchorEnd(1), Width = Dim.Fill(), Height = 1 };
    private (string Text, DateTimeOffset Until)? shown;
    private bool help;

    public OverviewView(IApplication app, ConsoleModel model, TimeProvider time, Func<PendingQuestion, bool, Task<ActionResult>> answer)
    {
        this.app = app;
        this.model = model;
        this.time = time;
        this.answer = answer;
        Title = "team console";
        Add(content, status);
        Refresh();
    }

    /// <summary>Rebuilds the text from the model (after each watcher poll) and drops a status older than 5 s.</summary>
    public void Refresh()
    {
        model.Selection.Reconcile(QuestionList, [.. model.Questions.Select(q => q.QuestionId)]);
        if (shown is { } s && time.GetUtcNow() >= s.Until)
        {
            shown = null;
        }
        content.Text = help ? HelpText : Render();
        status.Text = shown?.Text ?? "y/n answer · ↑/↓ select · ? help · q quit";
        SetNeedsDraw();
    }

    /// <summary>A key from the application-level handler; true if used. Nothing is used while a text field has focus.</summary>
    public bool HandleKey(Key key)
    {
        if (TextHasFocus(this))
        {
            return false;
        }
        if (key == Key.CursorDown || key == Key.CursorUp)
        {
            Move(key == Key.CursorDown ? 1 : -1);
        }
        else if (key == Key.Y || key == Key.N)
        {
            Answer(key == Key.Y);
        }
        else if (key == new Key('?'))
        {
            help = !help;
        }
        else
        {
            return false;
        }
        Refresh();
        return true;
    }

    /// <summary>Shows <paramref name="text"/> in the status line for <see cref="StatusDuration"/>.</summary>
    public void ShowStatus(string text)
    {
        shown = (ConsoleText.SafeOneLine(text), time.GetUtcNow() + StatusDuration);
        Refresh();
    }

    private string Render()
    {
        var text = new StringBuilder();
        var selected = model.Selection.Get(QuestionList);
        var now = time.GetUtcNow();
        if (model.Questions.Count == 0)
        {
            text.AppendLine("No pending questions.");
        }
        else
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"Pending questions ({model.Questions.Count})");
            foreach (var q in model.Questions)
            {
                var project = model.Find(q.ProjectId)?.Known.Name ?? q.ProjectId;
                text.AppendLine(CultureInfo.InvariantCulture,
                    $"{(q.QuestionId == selected ? "> " : "  ")}{Safe(project)} · {Safe(q.Agent)} · {Safe(q.Tool)} · {(q.Request is null ? "…" : Safe(q.Request))} · {TimeLeft(q.ExpiresAt - now)}");
            }
        }
        text.AppendLine();
        if (model.Projects.Count == 0)
        {
            text.AppendLine(NoProjects);
            text.AppendLine(KnownProjects.NothingFoundHint);
        }
        foreach (var project in model.Projects)
        {
            var snapshot = project.Snapshot;
            text.AppendLine(CultureInfo.InvariantCulture, $"{Safe(project.Known.Name)}  {Lower(snapshot.State)}");
            text.AppendLine(snapshot.Runners.Count == 0
                ? "  no agents"
                : "  " + string.Join("   ", snapshot.Runners.Select(r => $"{Safe(r.Agent)} [{r.Status.Label}]")));
        }
        return text.ToString().TrimEnd();
    }

    private void Move(int step)
    {
        var ids = model.Questions.Select(q => q.QuestionId).ToList();
        if (ids.Count == 0)
        {
            return;
        }
        var at = Math.Max(0, ids.IndexOf(model.Selection.Get(QuestionList) ?? ids[0]));
        model.Selection.Set(QuestionList, ids[Math.Clamp(at + step, 0, ids.Count - 1)]);
    }

    private void Answer(bool yes)
    {
        var id = model.Selection.Get(QuestionList);
        if (model.Questions.FirstOrDefault(q => q.QuestionId == id) is not { } question)
        {
            return;
        }
        if (model.Find(question.ProjectId)?.Snapshot.State == ProjectState.Offline)
        {
            ShowStatus($"Cannot answer: the server of {model.Find(question.ProjectId)!.Known.Name} is offline (server offline).");
            return;
        }
        var task = answer(question, yes);
        if (task.IsCompleted)
        {
            ShowStatus(Outcome(task));
        }
        else
        {
            task.ContinueWith(t => app.Invoke(() => ShowStatus(Outcome(t))), TaskScheduler.Default);
        }
    }

    private static string Outcome(Task<ActionResult> task) =>
        task.IsCompletedSuccessfully ? task.Result.Text : $"Not answered: {task.Exception?.GetBaseException().Message ?? "cancelled"}";

    private static bool TextHasFocus(View view) =>
        view.SubViews.Any(v => v is TextField { HasFocus: true } || TextHasFocus(v));

    private static string TimeLeft(TimeSpan left) =>
        left <= TimeSpan.Zero ? "expired"
        : left < TimeSpan.FromMinutes(1) ? "<1m left"
        : $"{((int)left.TotalMinutes).ToString(CultureInfo.InvariantCulture)}m left";

    private static string Safe(string text) => ConsoleText.SafeOneLine(text);

    private static string Lower(ProjectState state) => state switch
    {
        ProjectState.FolderNotFound => "folder not found",
        _ => state.ToString().ToLowerInvariant(),
    };
}
