using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;

namespace AgentTeam.Cli.Console.Views.Dialogs;

/// <summary>
/// T-41: a permission request, whole, answered here: `y` approves only once the end of the request has been on screen, `n`
/// denies; Esc or Enter closes without an answer. For the first <see cref="Pause"/> both do nothing, so the second half
/// of a double press decides nothing.
/// </summary>
public sealed class RequestDialog : TextDialog
{
    /// <summary>How long `y`/`n` do nothing after the dialog came up.</summary>
    public static readonly TimeSpan Pause = ProjectView.NewQuestionPause;

    private readonly StyledText keys = new() { X = 0, Y = Pos.AnchorEnd(1), Width = Dim.Fill(), Height = 1 };
    private readonly TimeProvider time;
    private readonly DateTimeOffset opened;

    public RequestDialog(string title, string request, TimeProvider time)
        : base(title, request, "↑/↓ scroll, Esc closes", footer: 1)
    {
        this.time = time;
        opened = time.GetUtcNow();
        Add(keys);
    }

    /// <summary>Yes or no; null when it was closed without an answer.</summary>
    public bool? Answer { get; private set; }

    protected override void OnShown() =>
        keys.Lines = [StyledLine.Of(EndShown ? "[y] yes  [n] no" : "[n] no  ·  scroll to the end to approve", Tone.Bold)];

    protected override bool OnKeyDown(Key key)
    {
        if (key == Key.Y || key == Key.N)
        {
            if (time.GetUtcNow() - opened >= Pause && (key == Key.N || EndShown))
            {
                Answer = key == Key.Y;
                App?.RequestStop();
            }
            return true;
        }
        return base.OnKeyDown(key);
    }
}
