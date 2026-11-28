using System.CommandLine;

namespace AgentTeam.Cli.Commands;

/// <summary>Comandi sui messaggi: send, inbox, ack, thread.</summary>
public static class MessageCommands
{
    public static IEnumerable<Command> Build(CommandFactory f)
    {
        yield return Send(f);
    }

    private static Command Send(CommandFactory f)
    {
        var to = new Argument<string>("to") { Description = "Destinatari separati da virgola (agente, agente@team, @team, @all, human)" };
        var text = new Argument<string>("testo") { Description = "Corpo del messaggio" };
        var command = f.Create("send", "Invia un messaggio", (_, _) => throw new NotImplementedException());
        command.Add(to);
        command.Add(text);
        return command;
    }
}
