using System.CommandLine;
using AgentTeam.Cli.Output;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>Comandi sui messaggi: send, inbox, ack, thread.</summary>
public static class MessageCommands
{
    public const int MaxInboxPage = 500;

    public static IEnumerable<Command> Build(CommandFactory f)
    {
        yield return Send(f);
        yield return Inbox(f);
        yield return Ack(f);
        yield return Thread(f);
    }

    private static Command Send(CommandFactory f)
    {
        var to = new Argument<string>("to") { Description = "Destinatari separati da virgola: agente, agente@team, @team, @all, human" };
        var text = new Argument<string>("testo") { Description = "Corpo del messaggio" };
        var type = new Option<string>("--type") { Description = "task, status, handoff, bug, question, answer, contract, directive, ack, info", DefaultValueFactory = _ => "info" };
        var thread = new Option<string?>("--thread") { Description = "Thread (default: id del messaggio)" };
        var replyTo = new Option<string?>("--reply-to") { Description = "Id del messaggio a cui rispondi" };
        var priority = new Option<string?>("--priority") { Description = "low, normal, high, urgent (default normal)" };
        var refs = new Option<string[]>("--ref") { Description = "Riferimento kind:value[:pushed], ripetibile", AllowMultipleArgumentsPerToken = false };
        var key = new Option<string?>("--key") { Description = "Chiave di idempotenza" };
        var command = f.Create("send", "Invia un messaggio", async (ctx, ct) =>
        {
            var p = ctx.Parse;
            var request = new SendMessageRequest
            {
                To = Parsing.Recipients(p.GetValue(to)!),
                Body = p.GetValue(text)!,
                Type = Parsing.Enum<MessageType>(p.GetValue(type)!, "--type"),
                Thread = p.GetValue(thread),
                ReplyTo = p.GetValue(replyTo),
                Priority = p.GetValue(priority) is { } prio ? Parsing.Enum<Priority>(prio, "--priority") : null,
                Refs = p.GetValue(refs) is { Length: > 0 } r ? [.. r.Select(Parsing.Ref)] : null,
                IdempotencyKey = p.GetValue(key),
            };
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var message = await api.SendAsync(project.Id, request, ct);
                ctx.Printer.Result(message, () => ctx.Printer.Line(
                    $"Inviato [{message.Id}] {Printer.Lower(message.Type)} → {string.Join(", ", message.Recipients)}  thread={message.Thread}"));
            }
            return 0;
        });
        command.Add(to);
        command.Add(text);
        command.Add(type);
        command.Add(thread);
        command.Add(replyTo);
        command.Add(priority);
        command.Add(refs);
        command.Add(key);
        return command;
    }

    private static Command Inbox(CommandFactory f)
    {
        var all = new Option<bool>("--all") { Description = "Anche i messaggi già confermati" };
        var limit = new Option<int>("--limit") { Description = "Numero massimo di messaggi (default 50)", DefaultValueFactory = _ => 50 };
        var ackOption = new Option<bool>("--ack") { Description = "Conferma anche i messaggi mostrati (non verranno più riproposti)" };
        var command = f.Create("inbox", "Mostra i messaggi ricevuti (non confermati, salvo --all)", async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var messages = await api.InboxAsync(project.Id, unackedOnly: !ctx.Parse.GetValue(all), ctx.Parse.GetValue(limit), ct,
                    ack: ctx.Parse.GetValue(ackOption));
                ctx.Printer.Messages(messages, "Nessun messaggio.");
            }
            return 0;
        });
        command.Add(all);
        command.Add(limit);
        command.Add(ackOption);
        return command;
    }

    private static Command Ack(CommandFactory f)
    {
        var ids = new Argument<string[]>("id") { Description = "Id dei messaggi da confermare", Arity = ArgumentArity.ZeroOrMore };
        var all = new Option<bool>("--all") { Description = "Conferma tutti i messaggi non confermati" };
        var command = f.Create("ack", "Conferma (ack) messaggi ricevuti", async (ctx, ct) =>
        {
            var given = ctx.Parse.GetValue(ids) ?? [];
            var ackAll = ctx.Parse.GetValue(all);
            if ((given.Length > 0) == ackAll)
            {
                throw new CliException(ErrorCodes.ValidationError, "Indica gli id dei messaggi oppure --all (non entrambi).",
                    new() { ["field"] = "id" });
            }
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var acked = new List<string>();
                if (ackAll)
                {
                    while (true)
                    {
                        var page = await api.InboxAsync(project.Id, unackedOnly: true, MaxInboxPage, ct);
                        if (page.Count == 0)
                        {
                            break;
                        }
                        await api.AckAsync(project.Id, [.. page.Select(m => m.Id)], ct);
                        acked.AddRange(page.Select(m => m.Id));
                        if (page.Count < MaxInboxPage)
                        {
                            break;
                        }
                    }
                }
                else
                {
                    await api.AckAsync(project.Id, given, ct);
                    acked.AddRange(given);
                }
                ctx.Printer.Result(new { acked }, () => ctx.Printer.Line($"Confermati {acked.Count} messaggi."));
            }
            return 0;
        });
        command.Add(ids);
        command.Add(all);
        return command;
    }

    private static Command Thread(CommandFactory f)
    {
        var thread = new Argument<string>("thread") { Description = "Nome del thread" };
        var command = f.Create("thread", "Mostra un thread in ordine cronologico", async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var name = ctx.Parse.GetValue(thread)!;
                var messages = await api.ThreadAsync(project.Id, name, ct);
                ctx.Printer.Messages(messages, $"Nessun messaggio nel thread {name}.");
            }
            return 0;
        });
        command.Add(thread);
        return command;
    }
}
