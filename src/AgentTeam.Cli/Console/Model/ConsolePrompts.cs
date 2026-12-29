namespace AgentTeam.Cli.Console.Model;

/// <summary>The screen that is open, for work that began on an earlier one.</summary>
public interface IOpenScreen
{
    void Refresh();

    void ShowStatus(string text, bool result = true);
}

/// <summary>
/// T-41: what `y` and `n` wait for: the confirmations asked, the commands that may still ask one, and how long the
/// permission question they would answer has been on screen. One for the whole console: a change of screen forgets
/// nothing. UI thread only, except <see cref="Closing"/>.
/// </summary>
public sealed class ConsolePrompts
{
    /// <summary>How long a confirmation that has just come up ignores `y`/`n`: the key may be meant for something else.</summary>
    public static readonly TimeSpan ConfirmationPause = TimeSpan.FromMilliseconds(500);

    /// <summary>How long `y`/`n` do nothing after another question took the place, or its request came on screen.</summary>
    public static readonly TimeSpan NewQuestionPause = TimeSpan.FromSeconds(1);

    private readonly Queue<(string Question, Action<bool?> Answered)> confirmations = new(); // the first one is on screen
    private readonly HashSet<object> mayAsk = [];
    private CancellationTokenSource closing = new();
    private DateTimeOffset? confirmShown; // null while it is not on screen

    private (string? Id, bool Loaded)? question; // null until a screen has been drawn
    private DateTimeOffset? changed; // null: it needs no pause
    private bool restart; // the pause starts when the question is on screen again
    private DateTimeOffset lastSeen;
    private Dictionary<(string? Id, bool Loaded), DateTimeOffset?> listed = []; // since when on the list; null: long enough

    /// <summary>The last screen built; null when the application ended.</summary>
    public IOpenScreen? Screen { get; set; }

    // ---- confirmations and the commands that ask them -----------------------------------------------------------------

    /// <summary>The confirmation to answer now.</summary>
    public string? Asking => confirmations.TryPeek(out var first) ? first.Question : null;

    /// <summary>Cancelled when the application that shows the questions ends: nobody can answer them any more.</summary>
    public CancellationToken Closing => closing.Token;

    /// <summary>True while a command just started may still ask its own question.</summary>
    public bool CommandMayAsk => mayAsk.Count > 0;

    public void Started(object command) => mayAsk.Add(command);

    /// <summary>The command's question was answered, or it ended.</summary>
    public void Settled(object command) => mayAsk.Remove(command);

    public void Ask(string text, Action<bool?> answered) => confirmations.Enqueue((text, answered));

    /// <summary>Told at each refresh and key whether the status line can be read.</summary>
    public void ShowConfirmation(bool visible, DateTimeOffset now) =>
        confirmShown = visible && confirmations.Count > 0 ? confirmShown ?? now : null;

    /// <summary>Takes the first confirmation when <paramref name="answer"/> counts now (Esc always does); null when it does not.</summary>
    public Action? Answer(bool? answer, bool cancel, DateTimeOffset now)
    {
        if (!cancel && (answer is null || confirmShown is not { } shown || now - shown < ConfirmationPause))
        {
            return null;
        }
        var (_, answered) = confirmations.Dequeue();
        confirmShown = null; // the next one, if any, has just come up
        return () => answered(cancel ? null : answer);
    }

    /// <summary>The application ends (quit, attach): what was asked is cancelled, also what a command has yet to ask.</summary>
    public void Close()
    {
        var ended = closing;
        closing = new CancellationTokenSource();
        Screen = null;
        HideQuestions();
        HideWindows();
        mayAsk.Clear();
        confirmShown = null;
        var open = confirmations.ToList();
        confirmations.Clear();
        foreach (var (_, answered) in open)
        {
            answered(null);
        }
        ended.Cancel(); // not disposed: a command still running holds its token
    }

    // ---- the permission question --------------------------------------------------------------------------------------

    /// <summary>
    /// Told before <see cref="ShowQuestion"/> which questions are pending: one that came while the console is open is new
    /// for <see cref="NewQuestionPause"/>, counted only while the list is <paramref name="visible"/>.
    /// </summary>
    public void ShowList(IEnumerable<(string? Id, bool Loaded)> pending, bool visible, DateTimeOffset now)
    {
        var before = listed;
        listed = [];
        foreach (var row in pending)
        {
            listed[row] = before.TryGetValue(row, out var since) ? visible && since == DateTimeOffset.MaxValue ? now : since
                : question is null ? null : visible ? now : DateTimeOffset.MaxValue;
        }
    }

    /// <summary>
    /// Told at each refresh and key which question `y`/`n` would answer. One that is not the last one seen waits for
    /// <see cref="NewQuestionPause"/>, counted only while <paramref name="visible"/>: not under a dialog, the help or
    /// "terminal too small", nor on another screen. The first one of the console needs no pause; nor does one the user
    /// <paramref name="selected"/>, unless it is new on the list or the one selected before was itself too new: then the key
    /// was meant for the list as it was.
    /// </summary>
    public void ShowQuestion(string? id, bool loaded, bool visible, DateTimeOffset now, bool selected = false)
    {
        var shown = (id, loaded);
        if (question is null)
        {
            (changed, restart) = (null, false);
        }
        else if (question != shown)
        {
            restart = !selected || JustCameUp(now) || (listed.GetValueOrDefault(shown) is { } since && now - since < NewQuestionPause);
            changed = null;
        }
        question = shown;
        if (!visible)
        {
            HideQuestions();
            return;
        }
        if (restart)
        {
            (changed, restart) = (now, false);
        }
        lastSeen = now;
    }

    /// <summary>A screen without permission questions: one that comes meanwhile is new on the next screen.</summary>
    public void ShowNoQuestions()
    {
        question ??= (null, false);
        HideQuestions();
    }

    /// <summary>The questions are off the screen: a pause that was not over starts again when they are back.</summary>
    private void HideQuestions()
    {
        restart |= Unfinished(changed);
        foreach (var (row, since) in listed)
        {
            listed[row] = Unfinished(since) ? DateTimeOffset.MaxValue : null;
        }
    }

    private bool Unfinished(DateTimeOffset? since) => since is { } at && lastSeen - at < NewQuestionPause;

    /// <summary>True while the question on screen is too new to answer.</summary>
    public bool JustCameUp(DateTimeOffset now) => restart || (changed is { } at && now - at < NewQuestionPause);

    // ---- the lead's approval `b` blocks (010) --------------------------------------------------------------------------

    private string? window; // the first one when the list was last on screen
    private DateTimeOffset? windowLeft; // when another one was seen to have left the first place
    private bool windowRestart; // its pause was covered before it was over
    private DateTimeOffset windowSeen;

    /// <summary>
    /// Told at each refresh and key which approval `b` would block (null: none). After another one was in its place `b` waits
    /// for <see cref="NewQuestionPause"/>, counted only while the list is <paramref name="visible"/>, as for the questions.
    /// </summary>
    public void ShowWindow(string? id, bool visible, DateTimeOffset now)
    {
        if (!visible)
        {
            HideWindows();
            return;
        }
        if (windowRestart || (window is not null && window != id))
        {
            windowLeft = now;
        }
        (window, windowRestart, windowSeen) = (id, false, now);
    }

    private void HideWindows() => windowRestart |= windowLeft is { } at && windowSeen - at < NewQuestionPause;

    /// <summary>True while the first approval on screen is too new there to block.</summary>
    public bool WindowJustChanged(DateTimeOffset now) => windowLeft is { } at && now - at < NewQuestionPause;
}
