using System.Globalization;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Contracts;
using AgentTeam.Runner;
using Terminal.Gui.App;
using Terminal.Gui.Input;

namespace AgentTeam.Cli.Console.Views;

/// <summary>T-41: what the views inside a project share: styled rows, the title with the clock, the agent keys and lines.</summary>
public abstract class ProjectScreen(IApplication app, ConsoleModel model, TimeProvider time, ScreenActions actions)
    : ConsoleScreen(app, model, time, actions)
{
    protected const string NoActivity = "No activity yet: it shows here when the agent runs (`s` starts it).";

    /// <summary>The screen's rows, each at most <paramref name="width"/> columns.</summary>
    protected abstract override IReadOnlyList<StyledLine> RenderLines(int width, int height);

    protected sealed override string Render() => "";

    /// <summary>`shop ● online ──── 21:14`, over the whole top border.</summary>
    protected string ProjectTitle(string projectId)
    {
        if (Model.Find(projectId) is not { } project)
        {
            return "";
        }
        var width = TerminalSize.Width - 4; // the corners and the title's own ends
        var clock = Time.GetUtcNow().ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
        var dot = project.Snapshot.State == ProjectState.Online ? "●" : "○";
        var name = new StyledLine().AddFit($"{Safe(project.Known.Name)} {dot} {StateLabel(project.Snapshot)}", width - clock.Length - 3);
        return $"{name.Runs.FirstOrDefault().Text} {new string('─', Math.Max(1, width - name.Width - clock.Length - 2))} {clock}";
    }

    // ---- the agent keys -----------------------------------------------------------------------------------------

    /// <summary>`1`-`9`, Tab, Shift+Tab: selects an agent of the project; null when the key is another one.</summary>
    protected bool? PickAgent(string projectId, Key key)
    {
        if (key.AsRune.Value is >= '1' and <= '9')
        {
            if (Model.Find(projectId)?.Snapshot.Runners is { } runners && key.AsRune.Value - '1' < runners.Count)
            {
                Model.Selection.Set(ConsoleModel.AgentList(projectId), runners[key.AsRune.Value - '1'].Agent);
            }
            return true;
        }
        if (key == Key.Tab || key == Key.Tab.WithShift)
        {
            StepAgent(projectId, key == Key.Tab ? 1 : -1, wrap: true);
            return true;
        }
        return null;
    }

    protected void StepAgent(string projectId, int step, bool wrap)
    {
        var agents = Model.Find(projectId)?.Snapshot.Runners.Select(r => r.Agent).ToList() ?? [];
        if (agents.Count == 0)
        {
            return;
        }
        var list = ConsoleModel.AgentList(projectId);
        var to = Math.Max(0, agents.IndexOf(Model.Selection.Get(list) ?? "")) + step;
        Model.Selection.Set(list, agents[wrap ? (to + agents.Count) % agents.Count : Math.Clamp(to, 0, agents.Count - 1)]);
    }

    // ---- an agent's lines ---------------------------------------------------------------------------------------

    /// <summary>`be-dev · claude · running for 3m · T-40`.</summary>
    protected StyledLine AgentHeader(ProjectSnapshot snapshot, RunnerView runner, int width, bool raw)
    {
        // 010: `permission (undo 0:24)`, when the server's request is known.
        var window = runner.Status.PermissionPhase == "undo"
            ? Model.UndoWindows(Time.GetUtcNow(), runner.ProjectId).FirstOrDefault(w => AgentActivity.SameAgent(w.Permission.Agent, runner.Agent)) : null;
        var label = window is null ? runner.Status.Label : $"permission (undo {window.TimeLeft(Time.GetUtcNow())})";
        var state = label + (runner.Since is { } since ? " for " + Duration(Time.GetUtcNow() - since) : "");
        var rest = new[] { runner.Cli, state, CurrentTask(snapshot, runner.Agent) }.OfType<string>().Select(p => " · " + Safe(p));
        return new StyledLine()
            .AddFit(Safe(runner.Agent), width, Tone.Bold)
            .AddFit((raw ? " (raw)" : "") + string.Concat(rest), width);
    }

    /// <summary>The numbers of the agent's `doing` task, with `+n` when there are more; null without one.</summary>
    protected static string? CurrentTask(ProjectSnapshot snapshot, string agent)
    {
        var doing = snapshot.Board?.Tasks.Where(t => t.Status == TaskState.Doing && AgentActivity.SameAgent(t.Assignee, agent)).ToList() ?? [];
        return doing.Count switch
        {
            0 => null,
            1 => doing[0].Number,
            _ => $"{doing[0].Number} +{(doing.Count - 1).ToString(CultureInfo.InvariantCulture)}",
        };
    }

    protected IReadOnlyList<Activity> ActivityOf(ConsoleProject project, string agent, AgentLog? log) =>
        AgentActivity.For(agent, log?.Activities ?? [], project.Snapshot.Feed, Model.Questions.Where(q => q.ProjectId == project.Known.ProjectId));

    /// <summary>`21:07 $ git fetch origin main`, cut to the width.</summary>
    protected static StyledLine ActivityLine(Activity activity, int width)
    {
        var (mark, tone) = activity.Kind switch
        {
            ActivityKind.Message => ("← ", Tone.Bold),
            ActivityKind.Command => ("$ ", Tone.Normal),
            ActivityKind.Edit => ("✎ ", Tone.Normal),
            ActivityKind.Error => ("✗ ", Tone.Red),
            ActivityKind.Question or ActivityKind.Permission => ("⚠ ", Tone.Yellow),
            ActivityKind.Tests => ("", activity.Text.Contains('✗', StringComparison.Ordinal) ? Tone.Red : Tone.Green),
            ActivityKind.Event => ("", Tone.Dim),
            _ => ("", Tone.Normal),
        };
        return new StyledLine()
            .AddFit(activity.At.ToLocalTime().ToString("HH:mm ", CultureInfo.InvariantCulture), width, Tone.Dim)
            .AddFit(mark + activity.Text, width, tone);
    }

    private static string Duration(TimeSpan time) =>
        time < TimeSpan.FromMinutes(1) ? "<1m"
        : time < TimeSpan.FromHours(1) ? string.Create(CultureInfo.InvariantCulture, $"{time.Minutes}m")
        : time < TimeSpan.FromDays(1) ? string.Create(CultureInfo.InvariantCulture, $"{time.Hours}h {time.Minutes}m")
        : string.Create(CultureInfo.InvariantCulture, $"{time.Days}d {time.Hours}h");
}
