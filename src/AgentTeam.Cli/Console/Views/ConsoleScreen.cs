using AgentTeam.Cli.Console.Model;
using AgentTeam.Cli.Console.Profiles;
using AgentTeam.Cli.Console.Views.Dialogs;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace AgentTeam.Cli.Console.Views;

/// <summary>What the screens can ask the console to do (the host wires them; tests record them).</summary>
public sealed class ScreenActions
{
    public Func<PendingQuestion, bool, Task<ActionResult>> Answer { get; init; } =
        (_, _) => Task.FromResult(new ActionResult(false, "Not answered: no connection to the console's actions."));

    /// <summary>010: blocks a lead's approval.</summary>
    public Func<UndoWindow, Task<ActionResult>> Block { get; init; } =
        _ => Task.FromResult(new ActionResult(false, "Not blocked: no connection to the console's actions."));

    /// <summary>Shows another view (the host rebuilds the screen from the model).</summary>
    public required Action<ConsoleView> Navigate { get; init; }

    /// <summary>Hands the terminal to the agent's CLI (`team attach`).</summary>
    public Action<string, string>? Attach { get; init; }

    /// <summary>The log of an agent (project id, agent).</summary>
    public Func<string, string, AgentLog>? OpenLog { get; init; }

    /// <summary>Runs a `team` command as human in a project (shortcuts, forms; the palette uses it too).</summary>
    public RunCommand Run { get; init; } = (_, _, _, _) =>
        Task.FromResult(new PaletteResult(1, "Not run: no connection to the console's actions."));

    /// <summary>The forms and the palette.</summary>
    public IConsoleDialogs? Dialogs { get; init; }

    /// <summary>Forgets a known project (projects.json entry only); the host also drops it from the model.</summary>
    public Func<string, ActionResult>? Forget { get; init; }

    /// <summary>Adds an agent from a profile (progress lines on the UI thread are the caller's business).</summary>
    public Func<AddAgentRequest, Action<string>, Task<AddAgentReport>>? AddAgent { get; init; }
}

/// <summary>
/// A console screen (contracts/console-ui.md): text built from <see cref="ConsoleModel"/> on each <see cref="Refresh"/>,
/// a footer (the main keys, or a result for 5 s), and the keys every view shares: `o` overview, `p` next project,
/// `1`–`9` a project on the overview, `Esc` back, `?` help. Keys come from the application-level handler (<see cref="HandleKey"/>, research R1) and are
/// ignored while a text field has focus. UI thread only.
/// </summary>
public abstract class ConsoleScreen : Window, IOpenScreen
{
    public static readonly TimeSpan StatusDuration = TimeSpan.FromSeconds(5);

    /// <inheritdoc cref="ConsolePrompts.ConfirmationPause"/>
    public static readonly TimeSpan ConfirmationPause = ConsolePrompts.ConfirmationPause;

    /// <summary>The most rows the footer takes; one on a low terminal.</summary>
    private const int MaxFooter = 3;

    // Labels take "_x" for a hot key: turned off, an underscore in a name or a command is text.
    private readonly Label content = new() { X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill(1), HotKeySpecifier = NoHotKey };
    private readonly StyledText styled = new() { X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill(1), Visible = false };
    private readonly Label status = new() { X = 0, Y = Pos.AnchorEnd(1), Width = Dim.Fill(), Height = 1, HotKeySpecifier = NoHotKey };
    private int footerRows = 1;
    private (string Text, DateTimeOffset Until)? shown;
    private bool help;
    private string? firstWindow; // the approval `b` would block, as drawn last
    private DateTimeOffset? windowLeft; // when the one before it went away

    private ConsolePrompts Prompts => Model.Prompts;

    /// <summary>The confirmation on screen.</summary>
    private string? Asking => Prompts.Asking;

    /// <summary>The screen to tell when work started here ends: another one may be open by then.</summary>
    private IOpenScreen Open => Prompts.Screen ?? this;

    protected ConsoleScreen(IApplication app, ConsoleModel model, TimeProvider time, ScreenActions actions)
    {
        Ui = app;
        Model = model;
        Time = time;
        Actions = actions;
        Title = DefaultTitle;
        model.Prompts.Screen = this;
        Add(content, styled, status);
    }

    private const string DefaultTitle = "team console";

    private static System.Text.Rune NoHotKey => (System.Text.Rune)0xffff;

    /// <summary>The screen for <see cref="ConsoleModel.View"/>.</summary>
    public static ConsoleScreen For(IApplication app, ConsoleModel model, TimeProvider time, ScreenActions actions)
    {
        ConsoleScreen screen = model.View switch
        {
            ConsoleView.Project p when model.Find(p.ProjectId) is not null => new ProjectView(app, model, time, actions),
            ConsoleView.Agent a when model.Find(a.ProjectId) is not null => new AgentView(app, model, time, actions),
            ConsoleView.Feed f when model.Find(f.ProjectId) is not null => new FeedView(app, model, time, actions),
            _ => new OverviewView(app, model, time, actions),
        };
        screen.Refresh();
        return screen;
    }

    /// <summary>The running application (View.App can be null before the screen is shown).</summary>
    protected IApplication Ui { get; }
    protected ConsoleModel Model { get; }
    protected TimeProvider Time { get; }
    protected ScreenActions Actions { get; }

    /// <summary>Below this the console shows a notice only (contracts/console-ui.md).</summary>
    public const int MinWidth = 40;
    public const int MinHeight = 10;

    /// <summary>Below this width the panes stack in one column.</summary>
    public const int WideWidth = 80;

    /// <summary>Below this height the footer and the "For you" box take fewer rows.</summary>
    public const int TallHeight = 20;

    public const string TooSmallText = "terminal too small";

    /// <summary>The terminal's size (a generous default before there is a driver).</summary>
    protected (int Width, int Height) TerminalSize => Ui.Screen is { Width: > 0, Height: > 0 } s ? (s.Width, s.Height) : (120, 40);

    protected bool TooSmall => TerminalSize is { Width: < MinWidth } or { Height: < MinHeight };

    /// <summary>True below 80 columns: the panes stack in one column.</summary>
    protected bool SingleColumn => TerminalSize.Width < WideWidth;

    /// <summary>The agent the agent keys (a s x X R m d) act on: the selected one in a list, the open one in its view.</summary>
    protected virtual string? SelectedAgent => null;

    /// <summary>True on a screen where `y`/`n` answer a permission question.</summary>
    protected virtual bool AnswersQuestions => false;

    /// <summary>The permission question they answer now.</summary>
    protected virtual PendingQuestion? Answerable => null;

    /// <summary>010: the leads' approvals this screen shows, the one `b` blocks first; null on a screen that shows none.</summary>
    protected virtual IReadOnlyList<UndoWindow>? Windows => null;

    /// <summary>The rows of the screen above the footer, inside the border.</summary>
    protected int ContentRows => Math.Max(0, TerminalSize.Height - 2 - footerRows);

    /// <summary>The footer: the main keys, separated by " · ".</summary>
    protected abstract string Hints { get; }

    /// <summary>The window's title (escaped).</summary>
    protected virtual string ScreenTitle => DefaultTitle;

    /// <summary>The screen's text from the model (unless it has <see cref="RenderLines"/>).</summary>
    protected abstract string Render();

    /// <summary>The screen as rows with colours, laid out for the given size; null for a plain text screen.</summary>
    protected virtual IReadOnlyList<StyledLine>? RenderLines(int width, int height) => null;

    /// <summary>This screen's own keys; true if used.</summary>
    protected abstract bool OnKey(Key key);

    /// <summary>Rebuilds the text from the model (after each poll) and drops a status older than 5 s.</summary>
    public void Refresh()
    {
        BeforeRender();
        Observe();
        var window = Windows is { Count: > 0 } windows ? windows[0].Permission.Id : null;
        if (window != firstWindow)
        {
            windowLeft = firstWindow is null ? windowLeft : Time.GetUtcNow();
            firstWindow = window;
        }
        if (shown is { } s && Time.GetUtcNow() >= s.Until)
        {
            shown = null;
        }
        var (width, height) = (TerminalSize.Width - 2, TerminalSize.Height - 2); // inside the border
        var footer = Footer(width);
        if (footer.Count != footerRows)
        {
            footerRows = footer.Count;
            status.Y = Pos.AnchorEnd(footerRows);
            status.Height = footerRows;
            content.Height = Dim.Fill(footerRows);
            styled.Height = Dim.Fill(footerRows);
        }
        status.Text = string.Join('\n', footer);
        Title = TooSmall ? DefaultTitle : ScreenTitle;
        var rows = TooSmall || help ? null : RenderLines(width, Math.Max(0, height - footerRows));
        styled.Visible = rows is not null;
        content.Visible = rows is null;
        styled.Lines = rows ?? [];
        content.Text = TooSmall ? TooSmallText : help ? HelpView.Text : rows is null ? Render() : "";
        SetNeedsDraw();
    }

    /// <summary>A question or a result wrapped, else the keys, whole ones on each row; fewer rows on a low terminal.</summary>
    private List<string> Footer(int width)
    {
        var max = TerminalSize.Height < TallHeight ? 1 : MaxFooter;
        if (TooSmall)
        {
            return [Asking ?? shown?.Text ?? ""];
        }
        if ((Asking ?? shown?.Text) is { } text)
        {
            return TextFit.Wrap(text, width, max);
        }
        var rows = new List<string> { "" };
        foreach (var hint in Hints.Split(" · "))
        {
            var longer = rows[^1].Length == 0 ? hint : rows[^1] + " · " + hint;
            if (longer.Length <= width || rows[^1].Length == 0)
            {
                rows[^1] = longer;
            }
            else if (rows.Count < max)
            {
                rows.Add(hint);
            }
            else
            {
                break; // the least important ones are last; `?` has them all
            }
        }
        return rows;
    }

    /// <summary>
    /// Asks a yes/no question in the status line: `y` → true, `n` → false, `Esc` → null (cancelled); other keys wait.
    /// `y` and `n` count only after <see cref="ConfirmationPause"/>. One asked while another is shown comes after it.
    /// </summary>
    public void Ask(string question, Action<bool?> answered)
    {
        Prompts.Ask(ConsoleText.SafeOneLine(question) + "  [y/n, Esc cancels]", answered);
        Open.Refresh();
    }

    /// <summary>Tells the prompts what can be read now: their pauses run only for what is on screen.</summary>
    private void Observe()
    {
        var now = Time.GetUtcNow();
        var covered = TooSmall || Ui.TopRunnableView is not (null or ConsoleScreen); // a dialog is open
        Prompts.ShowConfirmation(!covered, now); // the help leaves the status line on screen
        Prompts.ShowList(Model.Questions.Select(q => ((string?)q.QuestionId, q.Request is not null)), AnswersQuestions && !covered && !help, now);
        if (AnswersQuestions)
        {
            Prompts.ShowQuestion(Answerable?.QuestionId, Answerable?.Request is not null, !covered && !help, now);
        }
        else
        {
            Prompts.ShowNoQuestions();
        }
    }

    /// <summary>The user selected the question to answer: it needs no pause, unless what was there before was too new.</summary>
    protected void QuestionSelected() =>
        Prompts.ShowQuestion(Answerable?.QuestionId, Answerable?.Request is not null, visible: true, Time.GetUtcNow(), selected: true);

    /// <summary>A key from the application-level handler; true if used. Nothing is used while a text field has focus.</summary>
    public bool HandleKey(Key key)
    {
        if (TextHasFocus(this))
        {
            return false;
        }
        Observe();
        if (Asking is not null)
        {
            // A question the screen is too small to show (resized after it was asked) cannot be answered yes or no: only Esc.
            if (TooSmall && key != Key.Esc)
            {
                return true;
            }
            bool? answer = key == Key.Y ? true : key == Key.N ? false : null;
            if (Prompts.Answer(answer, cancel: key == Key.Esc, Time.GetUtcNow()) is { } answered)
            {
                Refresh();
                answered();
            }
            return true;
        }
        // No action on something that is not on screen (finding 4): with the help or "terminal too small" showing, the
        // views' keys (y/n answers, stop, restart…) do nothing; `?` and Esc close the help.
        if (help || TooSmall)
        {
            if (help && (key == new Key('?') || key == Key.Esc))
            {
                help = false;
                Refresh();
            }
            return true;
        }
        var used = OnKey(key) || ActionKey(key) || CommonKey(key);
        if (used)
        {
            Refresh();
        }
        return used;
    }

    /// <summary>
    /// Shows <paramref name="text"/> in the status line for <see cref="StatusDuration"/> and, as a result, appends it to
    /// the palette's output pane (contracts/console-ui.md); a notice such as "running" is only shown.
    /// </summary>
    public void ShowStatus(string text, bool result = true)
    {
        shown = (ConsoleText.SafeOneLine(text), Time.GetUtcNow() + StatusDuration);
        if (result)
        {
            Model.PaletteOutput.Add(text);
        }
        Refresh();
    }

    /// <summary>Work before each render (reading a log, reconciling selections).</summary>
    protected virtual void BeforeRender()
    {
    }

    protected void Go(ConsoleView view) => Actions.Navigate(view);

    /// <summary>Shows an action's result when it completes (on the UI thread), after <paramref name="ended"/>.</summary>
    protected void ShowWhenDone(Task<ActionResult> task, string failurePrefix, Action? ended = null)
    {
        void Done(Task<ActionResult> t)
        {
            ended?.Invoke();
            Open.ShowStatus(Outcome(t, failurePrefix));
        }
        if (task.IsCompleted)
        {
            Done(task);
        }
        else
        {
            task.ContinueWith(t => Ui.Invoke(() => Done(t)), TaskScheduler.Default);
        }
    }

    private const string LoadingRequest = "loading request: wait until it is shown.";

    /// <summary>`v`, or `y` on a cut request: the whole request of a pending question in a dialog that can answer it.</summary>
    protected void ViewRequest(PendingQuestion? question)
    {
        if (question is null)
        {
            ShowStatus("No permission question to view.", result: false);
        }
        else if (question.Request is not { } request)
        {
            ShowStatus($"{question.Agent}: {LoadingRequest}", result: false);
        }
        else if (Actions.Dialogs?.ShowRequest($"{question.Agent}: permission request", request) is { } yes)
        {
            AnswerQuestion(question, yes, cut: false);
        }
    }

    /// <summary>`y` or `n` on the screen: nothing while the question has just come up, the key may be meant for the one before.</summary>
    protected void AnswerKey(PendingQuestion question, bool yes, bool cut)
    {
        if (Prompts.JustCameUp(Time.GetUtcNow()))
        {
            ShowStatus("This question has just come up: read it, then answer.", result: false);
        }
        else
        {
            AnswerQuestion(question, yes, cut);
        }
    }

    /// <summary>
    /// Sends y/n for a pending question. Not for an offline project, not while a command just started may still ask its
    /// own question (the key may be meant for that one), and no yes to a request that is not on screen yet. A yes to one
    /// that is <paramref name="cut"/> on screen opens it whole: only a yes there approves it.
    /// </summary>
    private void AnswerQuestion(PendingQuestion question, bool yes, bool cut)
    {
        if (Model.Find(question.ProjectId) is { Snapshot.State: ProjectState.Offline } offline)
        {
            ShowStatus($"Cannot answer: the server of {offline.Known.Name} is offline (server offline).");
            return;
        }
        if (Prompts.CommandMayAsk)
        {
            ShowStatus("Not answered: the command just started may still ask its own question. Try again when it is done.", result: false);
            return;
        }
        if (yes && question.Request is null)
        {
            ShowStatus($"Not answered: {LoadingRequest}", result: false);
            return;
        }
        if (yes && cut)
        {
            ViewRequest(question);
            return;
        }
        ShowWhenDone(Actions.Answer(question, yes), "Not answered: ");
    }

    /// <summary>
    /// `b`: blocks the first approval on screen, at once and without a question: the time is short, and a wrong block only
    /// denies. Not for a second after another one was there: the key may be meant for that one.
    /// </summary>
    private void BlockFirst()
    {
        if (Windows is not { Count: > 0 } windows)
        {
            ShowStatus("No lead approval to block.", result: false);
            return;
        }
        var window = windows[0];
        if (windowLeft is { } at && Time.GetUtcNow() - at < ConsolePrompts.NewQuestionPause)
        {
            ShowStatus("Not blocked: this approval has just taken its place on screen. Read it, then block.", result: false);
            return;
        }
        if (Model.Find(window.ProjectId) is { Snapshot.State: ProjectState.Offline } offline)
        {
            ShowStatus($"Cannot block: the server of {offline.Known.Name} is offline.");
            return;
        }
        Model.Blocking.Add(window.Permission.Id);
        ShowStatus($"Blocking {window.Agent}…", result: false);
        var task = Actions.Block(window);
        ShowWhenDone(task, "Not blocked: ", () =>
        {
            if (!task.IsCompletedSuccessfully || !task.Result.Ok)
            {
                Model.Blocking.Remove(window.Permission.Id);
            }
        });
    }

    /// <summary>`v` without a question to view: the whole request of the first approval on screen. False when there is none.</summary>
    protected bool ViewWindow()
    {
        if (Answerable is not null || Windows is not { Count: > 0 } windows)
        {
            return false;
        }
        Actions.Dialogs?.ShowText(LeadAnswers.Title(windows[0].Permission), LeadAnswers.FullText(windows[0].Permission));
        return true;
    }

    protected static string TimeLeft(TimeSpan left) =>
        left <= TimeSpan.Zero ? "expired"
        : left < TimeSpan.FromMinutes(1) ? "<1m left"
        : $"{((int)left.TotalMinutes).ToString(System.Globalization.CultureInfo.InvariantCulture)}m left";

    protected static string Safe(string text) => ConsoleText.SafeOneLine(text);

    /// <summary>A project's state as shown: an offline project keeps its last known state on screen.</summary>
    protected static string StateLabel(ProjectSnapshot snapshot) => snapshot.State switch
    {
        ProjectState.Offline => "offline (last known state)" + (snapshot.Error is { } e ? ": " + Safe(e) : ""),
        ProjectState.FolderNotFound => "folder not found",
        ProjectState.Mismatch => "folder now holds another project (not followed)",
        _ => snapshot.State.ToString().ToLowerInvariant(),
    };

    /// <summary>
    /// The action keys (contracts/console-ui.md): `a` `s` `x` `X` `R` on the selected agent, `m` `d` on the agent or the
    /// project, `t` and `A` on the project, `f` its feed. Each runs the same `team` command as the palette would; `a`
    /// is the only key that attaches.
    /// </summary>
    private bool ActionKey(Key key)
    {
        if (CurrentProject() is not { } projectId)
        {
            return false;
        }
        var agent = SelectedAgent;
        switch (key.AsRune.Value)
        {
            case 'a' when agent is not null:
                Actions.Attach?.Invoke(projectId, agent); // the host asks before interrupting a turn
                return true;
            case 's' when agent is not null:
                RunAction(projectId, ["up", agent]);
                return true;
            case 'x' when agent is not null:
                RunAction(projectId, ["stop", agent]);
                return true;
            case 'X' when agent is not null:
                RunAction(projectId, ["stop", "--now", agent]); // the command line asks first
                return true;
            case 'R' when agent is not null:
                RunAction(projectId, ["restart", agent]);
                return true;
            case 'm':
            case 'd':
                Compose(projectId, agent, directive: key.AsRune.Value == 'd');
                return true;
            case 't' when Model.View is ConsoleView.Project:
                AddTask(projectId);
                return true;
            case 'A' when Model.View is ConsoleView.Project:
                AddAgent(projectId);
                return true;
            case 'f':
                Go(new ConsoleView.Feed(projectId));
                return true;
            default:
                return false;
        }
    }

    /// <summary>`A`: profile, name, folder and confirmation in dialogs, then the run in the background with its steps reported.</summary>
    private void AddAgent(string projectId)
    {
        if (Model.Find(projectId) is not { } project || Actions.Dialogs is not { } dialogs || Actions.AddAgent is not { } add)
        {
            return;
        }
        if (Model.AddAgentRunning)
        {
            ShowStatus("An add-agent run is already in progress.");
            return;
        }
        if (dialogs.AskAddAgent(project.Known) is not { } request)
        {
            return;
        }
        Model.AddAgentRunning = true;
        ShowStatus($"Adding {request.AgentName} from profile {request.Profile.Name}…");
        var task = add(request, line => Ui.Invoke(() => Open.ShowStatus(line)));
        task.ContinueWith(t => Ui.Invoke(() =>
        {
            Model.AddAgentRunning = false;
            Open.ShowStatus(t.IsCompletedSuccessfully ? t.Result.Text(request.AgentName) : $"Adding {request.AgentName} failed: {t.Exception?.GetBaseException().Message}");
        }), TaskScheduler.Default);
    }

    private void Compose(string projectId, string? agent, bool directive)
    {
        var form = Actions.Dialogs?.Ask(directive ? "Send a directive" : "Send a message",
            [new FormField("to", "To", Required: true, Initial: agent ?? ""), new FormField("body", directive ? "Directive" : "Message", Required: true)]);
        if (form is not null)
        {
            RunAction(projectId, ["send", "--type", directive ? "directive" : "info", "--", form["to"], form["body"]]);
        }
    }

    private void AddTask(string projectId)
    {
        var form = Actions.Dialogs?.Ask("Add a task",
            [new FormField("title", "Title", Required: true), new FormField("assignee", "Assign to"), new FormField("team", "Team")]);
        if (form is null)
        {
            return;
        }
        List<string> args = ["task", "add"];
        if (form["assignee"].Length > 0)
        {
            args.AddRange(["--assign", form["assignee"]]);
        }
        if (form["team"].Length > 0)
        {
            args.AddRange(["--team", form["team"]]);
        }
        args.AddRange(["--", form["title"]]);
        RunAction(projectId, args);
    }

    /// <summary>Runs a command through the same code as the palette (confirmations in the status line); the result goes to the status line.</summary>
    private void RunAction(string projectId, IReadOnlyList<string> args)
    {
        ShowStatus($"Running team {string.Join(' ', args.Take(2).Where(a => a != "--"))}…", result: false);
        var command = new object();
        var closing = Prompts.Closing;
        Prompts.Started(command);
        var task = Actions.Run(projectId, args, question => ConfirmAsync(question, command, closing), CancellationToken.None);
        ShowWhenDone(ToAction(task), "Failed: ", () => Prompts.Settled(command));
    }

    private static async Task<ActionResult> ToAction(Task<PaletteResult> task) => (await task).ToAction();

    /// <summary>
    /// A command's question, from its background task, on the screen that is open by then. A command asks once: then
    /// `y`/`n` are free again. No when the application is gone: nobody can answer.
    /// </summary>
    private Task<bool> ConfirmAsync(string question, object command, CancellationToken closing)
    {
        if (closing.IsCancellationRequested)
        {
            return Task.FromResult(false);
        }
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        closing.Register(() => answer.TrySetResult(false));
        Ui.Invoke(() => Ask(question, a =>
        {
            Prompts.Settled(command);
            answer.TrySetResult(a == true);
        }));
        return answer.Task;
    }

    private bool CommonKey(Key key)
    {
        if (key == new Key('?'))
        {
            help = !help;
            return true;
        }
        if (key == new Key('b') && Windows is not null)
        {
            BlockFirst();
            return true;
        }
        if (key.AsRune.Value == 'P')
        {
            if (Actions.Dialogs?.ManageProfiles() is { } done)
            {
                ShowStatus(done);
            }
            return true;
        }
        if (key == new Key(':'))
        {
            var projectId = CurrentProject() ?? Model.Projects.FirstOrDefault()?.Known.ProjectId;
            if (projectId is null || Actions.Dialogs is null)
            {
                ShowStatus("No project to run commands in.");
            }
            else
            {
                Actions.Dialogs.Palette(projectId);
            }
            return true;
        }
        if (key == new Key('o'))
        {
            Go(ConsoleView.Overview);
            return true;
        }
        if (key == new Key('p'))
        {
            var ids = Model.Projects.Select(p => p.Known.ProjectId).ToList();
            if (ids.Count > 0)
            {
                var at = CurrentProject() is { } pid ? ids.IndexOf(pid) : -1;
                Go(new ConsoleView.Project(ids[(at + 1) % ids.Count], ProjectPane.Agents));
            }
            return true;
        }
        if (key.AsRune.Value is >= '1' and <= '9')
        {
            // Projects are numbered on the overview only; inside a project the numbers are its agents'.
            var index = key.AsRune.Value - '1';
            if (CurrentProject() is null && index < Model.Projects.Count)
            {
                Go(new ConsoleView.Project(Model.Projects[index].Known.ProjectId, ProjectPane.Agents));
            }
            return true;
        }
        if (key == Key.Esc)
        {
            switch (Model.View)
            {
                case ConsoleView.Agent a:
                    Go(new ConsoleView.Project(a.ProjectId, ProjectPane.Agents));
                    break;
                case ConsoleView.Feed f:
                    Go(new ConsoleView.Project(f.ProjectId, ProjectPane.Agents));
                    break;
                case ConsoleView.Project:
                    Go(ConsoleView.Overview);
                    break;
            }
            return true;
        }
        return false;
    }

    private string? CurrentProject() => Model.View switch
    {
        ConsoleView.Project p => p.ProjectId,
        ConsoleView.Agent a => a.ProjectId,
        ConsoleView.Feed f => f.ProjectId,
        _ => null,
    };

    private static string Outcome(Task<ActionResult> task, string failurePrefix) =>
        task.IsCompletedSuccessfully ? task.Result.Text : $"{failurePrefix}{task.Exception?.GetBaseException().Message ?? "cancelled"}";

    private static bool TextHasFocus(View view) =>
        view.SubViews.Any(v => v is TextField { HasFocus: true } || TextHasFocus(v));
}
