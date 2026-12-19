namespace AgentTeam.Cli.Console.Views;

/// <summary>The help (`?`): every key of contracts/console-ui.md, the same on every screen.</summary>
public static class HelpView
{
    public const string Text =
        "Keys\n" +
        "  y / n    answer the selected permission question yes / no\n" +
        "  ↑ / ↓    select a question or an agent\n" +
        "  Enter    attach to the agent's CLI (asks before interrupting a turn)\n" +
        "  l        the agent's log (r: readable / raw JSON lines)\n" +
        "  s        start the agent        (team up)\n" +
        "  x / X    stop the agent / stop now, interrupting its turn (X asks)\n" +
        "  R        restart the agent      (team restart)\n" +
        "  m / d    send a message / a directive (agent or project)\n" +
        "  t        add a task (project)\n" +
        "  a        add an agent from a profile (project)\n" +
        "  P        manage custom profiles\n" +
        "  f        forget a project whose folder is gone (overview)\n" +
        "  :        command palette: any team command, as human, in the project\n" +
        "  o        overview\n" +
        "  p        next project\n" +
        "  1-9      project by number\n" +
        "  Esc      back / close a dialog\n" +
        "  ?        show or hide this help\n" +
        "  q        quit";
}
