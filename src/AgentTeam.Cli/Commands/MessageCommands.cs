using System.CommandLine;
using AgentTeam.Cli.Output;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>Message commands: send, inbox, ack, thread.</summary>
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
        var to = new Argument<string>("to") { Description = "Comma-separated recipients: agent, agent@team, @team, @all, human" };
        var text = new Argument<string>("text") { Description = "Message body" };
        var type = new Option<string>("--type") { Description = "task, status, handoff, bug, question, answer, contract, directive, ack, info", DefaultValueFactory = _ => "info" };
        var thread = new Option<string?>("--thread") { Description = "Thread (default: the message id)" };
        var replyTo = new Option<string?>("--reply-to") { Description = "Id of the message you are replying to" };
        var priority = new Option<string?>("--priority") { Description = "low, normal, high, urgent (default normal)" };
        var refs = new Option<string[]>("--ref") { Description = "Reference kind:value[:pushed], repeatable", AllowMultipleArgumentsPerToken = false };
        var quiet = new Option<bool>("--no-wake") { Description = "Deliver info without starting managed turns" };
        var key = new Option<string?>("--key") { Description = "Idempotency key" };
        var command = f.Create("send", "Send a message", async (ctx, ct) =>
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
                NoWake = p.GetValue(quiet) ? true : null,
                IdempotencyKey = p.GetValue(key),
            };
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var message = await api.SendAsync(project.Id, request, ct);
                ctx.Printer.Result(message, () => ctx.Printer.Line(
                    $"Sent [{message.Id}] {Printer.Lower(message.Type)} → {string.Join(", ", message.Recipients)}{Printer.InPlaceOf(message, " ")}  thread={message.Thread}"));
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
        command.Add(quiet);
        command.Add(key);
        return command;
    }

    private static Command Inbox(CommandFactory f)
    {
        var all = new Option<bool>("--all") { Description = "Also messages already acknowledged" };
        var limit = new Option<int>("--limit") { Description = "Maximum number of messages (default 50)", DefaultValueFactory = _ => 50 };
        var ackOption = new Option<bool>("--ack") { Description = "Also acknowledge the messages shown (they will not be shown again)" };
        var command = f.Create("inbox", "Show received messages (unacknowledged ones, unless --all)", async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var messages = await api.InboxAsync(project.Id, unackedOnly: !ctx.Parse.GetValue(all), ctx.Parse.GetValue(limit), ct,
                    ack: ctx.Parse.GetValue(ackOption));
                ctx.Printer.Messages(messages, "No messages.");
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
        var ids = new Argument<string[]>("id") { Description = "Ids of the messages to acknowledge", Arity = ArgumentArity.ZeroOrMore };
        var all = new Option<bool>("--all") { Description = "Acknowledge all unacknowledged messages" };
        var command = f.Create("ack", "Acknowledge (ack) received messages", async (ctx, ct) =>
        {
            var given = ctx.Parse.GetValue(ids) ?? [];
            var ackAll = ctx.Parse.GetValue(all);
            if ((given.Length > 0) == ackAll)
            {
                throw new CliException(ErrorCodes.ValidationError, "Give the message ids or --all (not both).",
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
                ctx.Printer.Result(new { acked }, () => ctx.Printer.Line($"Acknowledged {acked.Count} messages."));
            }
            return 0;
        });
        command.Add(ids);
        command.Add(all);
        return command;
    }

    private static Command Thread(CommandFactory f)
    {
        var thread = new Argument<string>("thread") { Description = "Thread name" };
        var command = f.Create("thread", "Show a thread in chronological order", async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var name = ctx.Parse.GetValue(thread)!;
                var messages = await api.ThreadAsync(project.Id, name, ct);
                ctx.Printer.Messages(messages, $"No messages in thread {name}.");
            }
            return 0;
        });
        command.Add(thread);
        return command;
    }
}
