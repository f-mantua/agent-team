using System.Globalization;
using System.Text;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console.Model;
using Terminal.Gui.App;
using Terminal.Gui.Input;

namespace AgentTeam.Cli.Console.Views;

/// <summary>
/// 006 T024: the all-projects overview (contracts/console-ui.md): pending questions of every project on top, then one
/// block per project with its agents' state badges; y/n answer the selected question, ↑/↓ select.
/// </summary>
public sealed class OverviewView : ConsoleScreen
{
    public const string QuestionList = "overview.questions";
    public const string NoProjects = "No projects yet.";

    public OverviewView(IApplication app, ConsoleModel model, TimeProvider time, Func<PendingQuestion, bool, Task<ActionResult>> answer)
        : this(app, model, time, new ScreenActions { Answer = answer, Navigate = v => model.View = v })
    {
        Refresh();
    }

    public OverviewView(IApplication app, ConsoleModel model, TimeProvider time, ScreenActions actions)
        : base(app, model, time, actions)
    {
    }

    protected override string Hints => "y/n answer · ↑/↓ select · 1-9 project · : palette · ? help · q quit";

    protected override void BeforeRender() =>
        Model.Selection.Reconcile(QuestionList, [.. Model.Questions.Select(q => q.QuestionId)]);

    protected override bool OnKey(Key key)
    {
        if (key == Key.CursorDown || key == Key.CursorUp)
        {
            Move(key == Key.CursorDown ? 1 : -1);
            return true;
        }
        if (key == Key.Y || key == Key.N)
        {
            Answer(key == Key.Y);
            return true;
        }
        if (key.AsRune.Value == 'f')
        {
            Forget();
            return true;
        }
        return false;
    }

    /// <summary>`f`: forgets the projects whose folder is gone, after a y/n (their credentials stay).</summary>
    private void Forget()
    {
        var gone = Model.Projects.Where(p => p.Snapshot.State == ProjectState.FolderNotFound).ToList();
        if (gone.Count == 0)
        {
            ShowStatus("No project to forget: only a project whose folder was not found can be forgotten.");
            return;
        }
        if (Actions.Forget is not { } forget)
        {
            return;
        }
        Ask($"Forget {string.Join(", ", gone.Select(p => Safe(p.Known.Name)))} (folder not found)? Credentials are kept.", answer =>
        {
            if (answer is not true)
            {
                return;
            }
            var results = gone.Select(p => forget(p.Known.ProjectId)).ToList();
            ShowStatus(string.Join(" ", results.Select(r => r.Text)));
        });
    }

    protected override string Render()
    {
        var text = new StringBuilder();
        var selected = Model.Selection.Get(QuestionList);
        var now = Time.GetUtcNow();
        if (Model.Questions.Count == 0)
        {
            text.AppendLine("No pending questions.");
        }
        else
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"Pending questions ({Model.Questions.Count})");
            foreach (var q in Model.Questions)
            {
                var project = Model.Find(q.ProjectId)?.Known.Name ?? q.ProjectId;
                text.AppendLine(CultureInfo.InvariantCulture,
                    $"{(q.QuestionId == selected ? "> " : "  ")}{Safe(project)} · {Safe(q.Agent)} · {Safe(q.Tool)} · {(q.Request is null ? "…" : Safe(q.Request))} · {TimeLeft(q.ExpiresAt - now)}");
            }
        }
        text.AppendLine();
        if (Model.Projects.Count == 0)
        {
            text.AppendLine(NoProjects);
            text.AppendLine(KnownProjects.NothingFoundHint);
        }
        var number = 0;
        foreach (var project in Model.Projects)
        {
            number++;
            var snapshot = project.Snapshot;
            var key = number <= 9 ? number.ToString(CultureInfo.InvariantCulture) : " ";
            text.AppendLine(CultureInfo.InvariantCulture, $"{key} {Safe(project.Known.Name)}  {StateLabel(snapshot)}");
            text.AppendLine(snapshot.Runners.Count == 0
                ? "    no agents"
                : "    " + string.Join("   ", snapshot.Runners.Select(r => $"{Safe(r.Agent)} [{r.Status.Label}]")));
        }
        return text.ToString().TrimEnd();
    }

    private void Move(int step)
    {
        var ids = Model.Questions.Select(q => q.QuestionId).ToList();
        if (ids.Count == 0)
        {
            return;
        }
        var at = Math.Max(0, ids.IndexOf(Model.Selection.Get(QuestionList) ?? ids[0]));
        Model.Selection.Set(QuestionList, ids[Math.Clamp(at + step, 0, ids.Count - 1)]);
    }

    private void Answer(bool yes)
    {
        var id = Model.Selection.Get(QuestionList);
        if (Model.Questions.FirstOrDefault(q => q.QuestionId == id) is not { } question)
        {
            return;
        }
        if (Model.Find(question.ProjectId) is { Snapshot.State: ProjectState.Offline } offline)
        {
            ShowStatus($"Cannot answer: the server of {offline.Known.Name} is offline (server offline).");
            return;
        }
        ShowWhenDone(Actions.Answer(question, yes), "Not answered: ");
    }

    private static string TimeLeft(TimeSpan left) =>
        left <= TimeSpan.Zero ? "expired"
        : left < TimeSpan.FromMinutes(1) ? "<1m left"
        : $"{((int)left.TotalMinutes).ToString(CultureInfo.InvariantCulture)}m left";
}
