using System.CommandLine;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>
/// `team wait` (R4): long-poll ripetuti su GET inbox/wait fino al timeout totale.
/// Arriva un messaggio → lo stampa ed esce 0; timeout → exit 10. Mai ack implicito.
/// </summary>
public static class WaitCommand
{
    /// <summary>Durata del prossimo long-poll in secondi; 0 = tempo scaduto.</summary>
    public static int NextPollSeconds(TimeSpan remaining, TimeSpan maxPerCall) => throw new NotImplementedException();

    public static Command Build(CommandFactory f)
    {
        var timeout = new Option<int>("--timeout") { Description = "Secondi di attesa totali (default 600)", DefaultValueFactory = _ => 600 };
        var command = f.Create("wait", "Attendi nuovi messaggi (da lanciare in background); esce 0 all'arrivo, 10 al timeout", async (ctx, ct) =>
        {
            var seconds = ctx.Parse.GetValue(timeout);
            if (seconds < 1)
            {
                throw new CliException(ErrorCodes.ValidationError, "--timeout deve essere almeno 1 secondo.", new() { ["field"] = "timeout" });
            }
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var time = ctx.Env.Time;
                var deadline = time.GetUtcNow() + TimeSpan.FromSeconds(seconds);
                var maxPerCall = Math.Max(1, (int)ctx.Env.MaxWaitPerCall.TotalSeconds);
                while (deadline - time.GetUtcNow() is var remaining && remaining > TimeSpan.Zero)
                {
                    var poll = Math.Clamp((int)Math.Ceiling(remaining.TotalSeconds), 1, maxPerCall);
                    if (await api.WaitAsync(project.Id, poll, ct) is { Count: > 0 } messages)
                    {
                        ctx.Printer.Messages(messages, "");
                        return 0;
                    }
                }
            }
            throw new CliException(ErrorCodes.WaitTimeout, $"Nessun messaggio entro {seconds} s. Rilancia `team --as {ctx.Agent} wait` per continuare ad attendere.");
        });
        command.Add(timeout);
        return command;
    }
}
