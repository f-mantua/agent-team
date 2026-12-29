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

    private readonly HashSet<(string Id, string? Request)> whole = []; // the questions drawn last, those not cut
    private (int Width, int Height) drawnFor;

    public OverviewView(IApplication app, ConsoleModel model, TimeProvider time, Func<PendingQuestion, bool, Task<ActionResult>> answer)
        : this(app, model, time, new ScreenActions { Answer = answer, Navigate = v => model.View = v })
    {
        Refresh();
    }

    public OverviewView(IApplication app, ConsoleModel model, TimeProvider time, ScreenActions actions)
        : base(app, model, time, actions)
    {
    }

    protected override string Hints => "y/n answer · v view request · ↑/↓ select · 1-9 project · : palette · ? help · q quit";

    protected override bool AnswersQuestions => true;

    protected override PendingQuestion? Answerable =>
        Model.Questions.FirstOrDefault(q => q.QuestionId == Model.Selection.Get(QuestionList));

    protected override IReadOnlyList<UndoWindow> Windows => Model.UndoWindows(Time.GetUtcNow());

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
        if (key == new Key('v'))
        {
            if (!ViewWindow())
            {
                ViewRequest(Answerable);
            }
            return true;
        }
        if (key.AsRune.Value == 'F')
        {
            Forget();
            return true;
        }
        return false;
    }

    /// <summary>`F`: forgets the projects whose folder is gone, after a y/n (their credentials stay).</summary>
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
        whole.Clear();
        drawnFor = TerminalSize;
        var windows = WindowRows(now);
        if (Model.Questions.Count == 0)
        {
            text.AppendLine("No pending questions.");
        }
        else
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"Pending questions ({Model.Questions.Count})");
            foreach (var q in QuestionsOnScreen(selected, windows.Count))
            {
                // One line each: a row that wrapped would push the ones below it off the screen.
                var row = (q.QuestionId == selected ? "> " : "  ") + Row(q, now);
                var line = TextFit.Fit(row, TerminalSize.Width - 2);
                if (line == row)
                {
                    whole.Add((q.QuestionId, q.Request));
                }
                text.AppendLine(line);
            }
        }
        foreach (var row in windows)
        {
            text.AppendLine(row);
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

    /// <summary>
    /// 010: the leads' approvals of every project that can still be blocked, two lines each for the first three; one line in
    /// all on a low terminal. `b` blocks the first.
    /// </summary>
    private List<string> WindowRows(DateTimeOffset now)
    {
        var windows = Windows;
        if (windows.Count == 0)
        {
            return [];
        }
        var width = TerminalSize.Width - 2;
        string Row(UndoWindow w) =>
            $"{w.TimeLeft(now)} · {Safe(Model.Find(w.ProjectId)?.Known.Name ?? w.ProjectId)} · {w.Agent}: {LeadAnswers.Action(w.Permission)}";
        if (ContentRows < TallHeight - 4)
        {
            return [TextFit.Fit("[b] block " + Row(windows[0]), width)];
        }
        var count = windows.Count.ToString(CultureInfo.InvariantCulture);
        var rows = new List<string> { "", TextFit.Fit($"Approved by a lead, not run yet ({count}): b blocks the first", width) };
        foreach (var w in windows.Take(3))
        {
            rows.Add(TextFit.Fit((w == windows[0] ? "[b] " : "    ") + Row(w), width));
            rows.Add(TextFit.Fit("      " + w.Approval, width));
        }
        if (windows.Count > 3)
        {
            rows.Add($"    and {(windows.Count - 3).ToString(CultureInfo.InvariantCulture)} more");
        }
        return rows;
    }

    /// <summary>All of them, or as many as leave the projects up to half the screen, scrolled with the selection.</summary>
    private IEnumerable<PendingQuestion> QuestionsOnScreen(string? selected, int taken)
    {
        var count = Model.Questions.Count;
        var rows = ContentRows - 1 - taken; // below the title, without the leads' approvals
        var projects = 1 + Math.Max(2, Model.Projects.Count * 2);
        var room = Math.Max(1, rows - Math.Min(projects, rows / 2));
        if (count <= room)
        {
            return Model.Questions;
        }
        var at = Math.Max(0, Model.Questions.ToList().FindIndex(q => q.QuestionId == selected));
        return Model.Questions.Skip(Math.Clamp(at - (room / 2), 0, count - room)).Take(room);
    }

    private void Move(int step)
    {
        var ids = Model.Questions.Select(q => q.QuestionId).ToList();
        if (ids.Count == 0)
        {
            return;
        }
        var at = ids.IndexOf(Model.Selection.Get(QuestionList) ?? ids[0]);
        if (at < 0)
        {
            return; // it went away since it was drawn: the refresh after this key selects its neighbour, with the pause
        }
        Model.Selection.Set(QuestionList, ids[Math.Clamp(at + step, 0, ids.Count - 1)]);
        QuestionSelected();
    }

    private void Answer(bool yes)
    {
        if (Answerable is { } question)
        {
            AnswerKey(question, yes, cut: drawnFor != TerminalSize || !whole.Contains((question.QuestionId, question.Request)));
        }
    }

    private string Row(PendingQuestion q, DateTimeOffset now)
    {
        var project = Model.Find(q.ProjectId)?.Known.Name ?? q.ProjectId;
        return $"{Safe(project)} · {Safe(q.Agent)} · {Safe(q.Tool)} · {(q.Request is null ? "…" : RequestText.Short(q.Request, q.Agent))} · {TimeLeft(q.ExpiresAt - now)}";
    }
}
