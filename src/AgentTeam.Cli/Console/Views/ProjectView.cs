using System.Globalization;
using System.Text.RegularExpressions;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Runner;
using Terminal.Gui.App;
using Terminal.Gui.Input;

namespace AgentTeam.Cli.Console.Views;

/// <summary>
/// 006 T033, T-41: one project (contracts/console-ui.md "Project view"): on the left the agents and the "For you" box with
/// the pending permission questions, on the right the selected agent's live activity. `1`-`9`, Tab and ↑/↓ change agent;
/// `y`/`n` answer the first question of the box; Enter opens a message, or the agent view: it never attaches.
/// </summary>
public sealed partial class ProjectView(IApplication app, ConsoleModel model, TimeProvider time, ScreenActions actions)
    : ProjectScreen(app, model, time, actions)
{
    /// <summary>From this width the left pane has states, tasks and CLIs; below it number, dot and name.</summary>
    public const int FullWidth = 100;

    /// <summary>How long `y`/`n` do nothing after a question took the first place, or its request came on screen.</summary>
    public static readonly TimeSpan NewQuestionPause = TimeSpan.FromSeconds(1);

    private const int FullPane = 30;
    private const int NarrowPane = 20;
    private const int StateWidth = 6;
    private const string OpenMark = " [↵]";

    private readonly Dictionary<string, AgentLog> logs = new(StringComparer.Ordinal);
    private Activity? marked;
    private (string? Id, bool Loaded)? firstQuestion; // null until the first render
    private DateTimeOffset? questionChanged;
    private bool requestCut;

    /// <summary>The project this screen was built for (the model may already name the next view).</summary>
    private string ProjectId { get; } = ((ConsoleView.Project)model.View).ProjectId;

    private string AgentList => ConsoleModel.AgentList(ProjectId);

    protected override string? SelectedAgent => Model.Selection.Get(AgentList);

    protected override string Hints =>
        "1-9/Tab agent · ↵ detail · m message · d directive · y/n permission · a attach · s/x/R start/stop/restart · f feed · ? help · q quit";

    protected override string ScreenTitle => ProjectTitle(ProjectId);

    private List<PendingQuestion> Questions => [.. Model.Questions.Where(q => q.ProjectId == ProjectId)];

    private AgentLog? Log => SelectedAgent is { } agent && logs.TryGetValue(agent, out var log) ? log : null;

    protected override void BeforeRender()
    {
        if (Model.Find(ProjectId) is { } project)
        {
            Model.Selection.Reconcile(AgentList, [.. project.Snapshot.Runners.Select(r => r.Agent)]);
        }
        if (SelectedAgent is { } agent)
        {
            if (!logs.ContainsKey(agent) && Actions.OpenLog?.Invoke(ProjectId, agent) is { } opened)
            {
                logs[agent] = opened;
            }
            Log?.Poll();
        }
        var question = Questions.FirstOrDefault();
        var first = (question?.QuestionId, question?.Request is not null);
        if (first != firstQuestion)
        {
            questionChanged = firstQuestion is null ? null : Time.GetUtcNow(); // not for what was there when the screen opened
            firstQuestion = first;
        }
    }

    protected override bool OnKey(Key key)
    {
        if (Model.Find(ProjectId) is null)
        {
            return false;
        }
        if (PickAgent(ProjectId, key) is { } handled)
        {
            return handled;
        }
        if (key == Key.CursorDown || key == Key.CursorUp)
        {
            StepAgent(ProjectId, key == Key.CursorDown ? 1 : -1, wrap: false);
            return true;
        }
        if (key == Key.Y || key == Key.N)
        {
            AnswerFirst(key == Key.Y);
            return true;
        }
        if (key == new Key('v'))
        {
            ViewRequest(Questions.FirstOrDefault());
            return true;
        }
        if (key == new Key('r'))
        {
            Model.RawActivity = !Model.RawActivity;
            return true;
        }
        if (key == Key.Enter && marked is { } message)
        {
            Actions.Dialogs?.ShowText(message.Text.Split(':')[0], message.Full());
            return true;
        }
        if ((key == Key.Enter || key == new Key('l')) && SelectedAgent is { } agent)
        {
            Go(new ConsoleView.Agent(ProjectId, agent, Model.RawActivity));
            return true;
        }
        return key == Key.Enter;
    }

    private void AnswerFirst(bool yes)
    {
        if (Questions.FirstOrDefault() is not { } question)
        {
            ShowStatus("No permission question to answer.", result: false);
        }
        else if (question.QuestionId != firstQuestion?.Id || Time.GetUtcNow() - questionChanged < NewQuestionPause)
        {
            ShowStatus("This question has just come up: read it, then answer.", result: false);
        }
        else
        {
            AnswerQuestion(question, yes, requestCut);
        }
    }

    protected override IReadOnlyList<StyledLine> RenderLines(int width, int height)
    {
        marked = null;
        if (Model.Find(ProjectId) is not { } project)
        {
            return [];
        }
        var runners = project.Snapshot.Runners;
        if (SingleColumn)
        {
            var box = ForYou(width, height);
            var agents = Agents(project, width, Math.Clamp(runners.Count + 1, 2, Math.Max(2, (height - box.Count) / 2)), full: false);
            List<StyledLine> top = [.. agents, .. box];
            return [.. top, .. Detail(project, width, height - top.Count)];
        }
        var full = TerminalSize.Width >= FullWidth;
        var pane = full ? FullPane : NarrowPane;
        var bottom = ForYou(pane, height);
        List<StyledLine> left = Agents(project, pane, Math.Max(2, height - bottom.Count), full);
        if (left.Count + bottom.Count < height)
        {
            left.Add(new StyledLine());
        }
        left.AddRange(bottom);
        var right = Detail(project, width - pane - 2, height);
        return [.. Enumerable.Range(0, height).Select(i =>
        {
            var line = new StyledLine();
            if (i < left.Count)
            {
                line.Add(left[i]);
            }
            line.PadTo(pane).Add("│ ", Tone.Dim);
            return i < right.Count ? line.Add(right[i]) : line;
        })];
    }

    // ---- left ---------------------------------------------------------------------------------------------------

    private List<StyledLine> Agents(ConsoleProject project, int width, int rows, bool full)
    {
        var runners = project.Snapshot.Runners;
        var room = rows - 1;
        var first = 0;
        var twoLines = full && runners.Count * 2 <= room;
        if (runners.Count > room)
        {
            var selected = Math.Max(0, runners.ToList().FindIndex(r => r.Agent == SelectedAgent));
            first = Math.Clamp(selected - (room / 2), 0, runners.Count - room);
        }
        var lines = new List<StyledLine>
        {
            StyledLine.Of(TextFit.Fit(runners.Count > room ? $"AGENTS ({runners.Count.ToString(CultureInfo.InvariantCulture)})" : "AGENTS", width), Tone.Bold),
        };
        if (runners.Count == 0)
        {
            lines.AddRange(TextFit.Wrap("no agents in .team/agents.json", width, Math.Max(1, room)).Select(l => StyledLine.Of(l, Tone.Dim)));
        }
        for (var i = first; i < Math.Min(runners.Count, first + room); i++)
        {
            var runner = runners[i];
            lines.Add(AgentLine(runner, i, width, full));
            if (twoLines)
            {
                var about = string.Join("  ", new[] { CurrentTask(project.Snapshot, runner.Agent), runner.Cli }.OfType<string>().Select(Safe));
                lines.Add(StyledLine.Of("    " + TextFit.Fit(about, width - 4), Tone.Dim));
            }
        }
        return lines;
    }

    private StyledLine AgentLine(RunnerView runner, int index, int width, bool full)
    {
        var selected = runner.Agent == SelectedAgent;
        var (dot, tone) = Dot(runner.Status.Display);
        var name = width - 4 - 3 - (full ? StateWidth + 1 : 0);
        var line = new StyledLine()
            .Add(index < 9 ? (index + 1).ToString(CultureInfo.InvariantCulture) + " " : "  ")
            .Add(dot, tone).Add(" ")
            .Add(TextFit.Cell(Safe(runner.Agent), name), selected ? Tone.Bold : Tone.Normal).Add(" ");
        if (full)
        {
            line.Add(TextFit.Cell(ShortState(runner.Status.Display), StateWidth) + " ", Tone.Dim);
        }
        var asks = Model.Questions.Any(q => q.ProjectId == ProjectId && q.Agent == runner.Agent);
        return line.Add(asks ? "⚠" : " ", Tone.Yellow).Add(selected ? "◀" : " ", Tone.Bold);
    }

    private static (string Dot, Tone Tone) Dot(DisplayState state) => state switch
    {
        DisplayState.Running or DisplayState.Starting or DisplayState.Permission or DisplayState.Attached => ("●", Tone.Green),
        DisplayState.Waiting or DisplayState.Paused => ("○", Tone.Grey),
        DisplayState.Failed or DisplayState.RunnerGone or DisplayState.Unknown => ("●", Tone.Red),
        _ => ("○", Tone.Dim),
    };

    private static string ShortState(DisplayState state) => state switch
    {
        DisplayState.Running => "run",
        DisplayState.Starting => "start",
        DisplayState.Permission => "ask",
        DisplayState.Attached => "attach",
        DisplayState.Waiting => "wait",
        DisplayState.Paused => "pause",
        DisplayState.Failed => "fail",
        DisplayState.RunnerGone => "gone",
        DisplayState.Unknown => "error",
        _ => "stop",
    };

    /// <summary>
    /// The request without the fixed words PermitDecision.Describe puts around tool, input and folder. Only when both ends
    /// are exactly those, for this agent; anything else is shown as it is.
    /// </summary>
    private static string WithoutWrapper(string request, string agent) =>
        Wrapper().Match(request) is { Success: true } match && match.Groups["agent"].Value == agent ? match.Groups["rest"].Value : request;

    [GeneratedRegex(@"\APermission request from (?<agent>\S+) \([A-Za-z0-9_.-]+\): tool (?<rest>.+)\. Answer yes or no\.\z")]
    private static partial Regex Wrapper();

    /// <summary>The box that is always there: the pending permission questions, the first one with its request and its keys.</summary>
    private List<StyledLine> ForYou(int width, int height)
    {
        var questions = Questions;
        var count = questions.Count.ToString(CultureInfo.InvariantCulture);
        if (questions.Count == 0)
        {
            return [StyledLine.Of(TextFit.Fit($"FOR YOU ({count})", width), Tone.Bold), StyledLine.Of(TextFit.Fit("nothing to answer", width), Tone.Dim)];
        }
        var first = questions[0];
        // The request names its tool; until it is fetched the tool is all there is.
        var request = $"{Safe(first.Agent)}: {(first.Request is { } r ? Safe(WithoutWrapper(r, first.Agent)) : Safe(first.Tool) + " …")}";
        var lines = new List<StyledLine> { StyledLine.Of(TextFit.Fit($"⚠ FOR YOU ({count})", width), Tone.Yellow) };
        var max = height < TallHeight - 4 ? 1 : 3;
        lines.AddRange(TextFit.Wrap(request, width, max).Select(l => StyledLine.Of(l)));
        requestCut = first.Request is not null && TextFit.Wrap(request, width, max + 1).Count > max;
        var keys = StyledLine.Of("[y] yes  [n] no", Tone.Bold);
        var left = " · " + TimeLeft(first.ExpiresAt - Time.GetUtcNow());
        lines.Add(keys.Width + left.Length <= width ? keys.Add(left) : keys); // whole or not at all
        if (requestCut)
        {
            lines.Add(StyledLine.Of(TextFit.Fit("[v] view request", width), Tone.Bold)); // `y` opens it too, before it can approve
        }
        if (questions.Count > 1 && height >= TallHeight - 4)
        {
            lines.Add(new StyledLine().AddFit($"then: {string.Join(", ", questions.Skip(1).Select(q => Safe(q.Agent)))}", width, Tone.Dim));
        }
        return lines;
    }

    // ---- right --------------------------------------------------------------------------------------------------

    private List<StyledLine> Detail(ConsoleProject project, int width, int height)
    {
        if (height <= 0 || project.Snapshot.Runners.FirstOrDefault(r => r.Agent == SelectedAgent) is not { } runner)
        {
            return [];
        }
        var lines = new List<StyledLine> { AgentHeader(project.Snapshot, runner, width, Model.RawActivity) };
        var rows = height - 1;
        if (Model.RawActivity)
        {
            lines.AddRange((Log?.RawTail(rows, width) ?? []).Select(l => StyledLine.Of(TextFit.Fit(l, width))));
            return lines;
        }
        var activity = ActivityOf(project, runner.Agent, Log).TakeLast(rows).ToList();
        if (activity.Count == 0)
        {
            lines.AddRange(TextFit.Wrap(NoActivity, width).Take(rows).Select(l => StyledLine.Of(l, Tone.Dim)));
        }
        marked = activity.LastOrDefault(a => a.Opens);
        lines.AddRange(activity.Select(a => a == marked
            ? ActivityLine(a, width - OpenMark.Length).PadTo(width - OpenMark.Length).Add(OpenMark, Tone.Bold)
            : ActivityLine(a, width)));
        return lines;
    }
}
