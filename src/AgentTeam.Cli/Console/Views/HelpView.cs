namespace AgentTeam.Cli.Console.Views;

/// <summary>The help (`?`): every key of contracts/console-ui.md, the same on every screen; whole on 80×24.</summary>
public static class HelpView
{
    public const string Text =
        "  1-9      overview: open a project; in a project: select an agent\n" +
        "  Tab      next agent (Shift+Tab: previous)\n" +
        "  ↑ / ↓    select an agent, a question, a message or a line\n" +
        "  Enter    open the message marked [↵] or the selected line, else the agent\n" +
        "  y / n    answer the first question of FOR YOU (overview: the selected one)\n" +
        "  v / b    view its whole request / block the lead's approval shown first\n" +
        "  l / r    the agent's activity, full width / raw JSON lines or readable\n" +
        "  a        attach to the agent's CLI (asks before interrupting a turn)\n" +
        "  s        start the agent        (team up)\n" +
        "  x / X    stop the agent / stop now, interrupting its turn (X asks)\n" +
        "  R        restart the agent      (team restart)\n" +
        "  m / d    send a message / a directive\n" +
        "  t / f    add a task / the project's feed, and back\n" +
        "  A        add an agent from a profile\n" +
        "  P        manage custom profiles\n" +
        "  F        overview: forget a project whose folder is gone\n" +
        "  :        command palette: any team command, as human, in the project\n" +
        "  o / p    overview / next project\n" +
        "  Esc      back / close a dialog\n" +
        "  ?        show or hide this help          q  quit";
}
