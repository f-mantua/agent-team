using AgentTeam.Cli.Console.Model;
using Terminal.Gui.App;
using Terminal.Gui.Input;

namespace AgentTeam.Cli.Console.Views;

/// <summary>
/// 006 T033: one agent's live log, readable as `team logs -f` (or the raw JSON lines with `r`); read again at each
/// refresh (every poll, 500 ms), so new lines show within 1 s.
/// </summary>
public sealed class AgentView(IApplication app, ConsoleModel model, TimeProvider time, ScreenActions actions)
    : ConsoleScreen(app, model, time, actions)
{
    private const int ShownLines = 200;

    private AgentLog? log;

    private ConsoleView.Agent Current => (ConsoleView.Agent)Model.View;

    protected override string ScreenHelp =>
        "  r      readable / raw JSON lines\n" +
        "  Enter  attach to the agent's CLI\n";

    protected override string Hints => "r raw · Enter attach · Esc back · ? help · q quit";

    protected override void BeforeRender()
    {
        if (Model.View is ConsoleView.Agent agent)
        {
            log ??= Actions.OpenLog?.Invoke(agent.ProjectId, agent.AgentName);
            log?.Poll();
        }
    }

    protected override bool OnKey(Key key)
    {
        if (Model.View is not ConsoleView.Agent agent)
        {
            return false;
        }
        if (key == new Key('r'))
        {
            Model.View = agent with { Raw = !agent.Raw }; // same screen, same log
            return true;
        }
        if (key == Key.Enter)
        {
            Actions.Attach?.Invoke(agent.ProjectId, agent.AgentName);
            return true;
        }
        return false;
    }

    protected override string Render()
    {
        if (Model.View is not ConsoleView.Agent || Model.Find(Current.ProjectId) is not { } project)
        {
            return "";
        }
        var header = $"{Safe(Current.AgentName)} · {Safe(project.Known.Name)}{(Current.Raw ? "  (raw)" : "")}";
        var lines = log?.Lines(Current.Raw) ?? [];
        return lines.Count == 0
            ? header + "\n\nNo log yet: the runner writes it once started (`team up`)."
            : header + "\n\n" + string.Join('\n', lines.TakeLast(ShownLines));
    }
}
