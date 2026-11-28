using System.CommandLine;
using AgentTeam.Cli.Output;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>`team ask` (domanda con attesa della risposta) e `team answer`.</summary>
public static class QuestionCommands
{
    public static IEnumerable<Command> Build(CommandFactory f)
    {
        yield return Ask(f);
        yield return Answer(f);
    }

    private static Command Ask(CommandFactory f)
    {
        var to = new Argument<string>("to") { Description = "Destinatario della domanda" };
        var text = new Argument<string>("domanda") { Description = "Testo della domanda" };
        var wait = new Option<int>("--wait") { Description = "Secondi di attesa della risposta (default 300)", DefaultValueFactory = _ => 300 };
        var thread = new Option<string?>("--thread") { Description = "Thread (default: id della domanda)" };
        var command = f.Create("ask", "Fai una domanda e attendi la risposta; esce 10 se non arriva in tempo", async (ctx, ct) =>
        {
            var seconds = ctx.Parse.GetValue(wait);
            if (seconds < 1)
            {
                throw new CliException(ErrorCodes.ValidationError, "--wait deve essere almeno 1 secondo.", new() { ["field"] = "wait" });
            }
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var time = ctx.Env.Time;
                var deadline = time.GetUtcNow() + TimeSpan.FromSeconds(seconds);
                // Una sola POST questions (la domanda va inviata una volta), lunga al massimo MaxAskPerCall.
                var first = WaitCommand.NextPollSeconds(deadline - time.GetUtcNow(), ctx.Env.MaxAskPerCall);
                var res = await api.AskAsync(project.Id, new AskRequest
                {
                    To = ctx.Parse.GetValue(to)!,
                    Body = ctx.Parse.GetValue(text)!,
                    Thread = ctx.Parse.GetValue(thread),
                    TimeoutSeconds = Math.Max(1, first),
                }, ct);
                var question = res.Question;
                // Poi si controlla il thread della domanda finché arriva un answer con replyTo = domanda.
                while (res.Answer is null && time.GetUtcNow() < deadline)
                {
                    await Task.Delay(ctx.Env.PollInterval, time, ct);
                    var messages = await api.ThreadAsync(project.Id, question.Thread, ct);
                    if (messages.FirstOrDefault(m => m.Type == MessageType.Answer && m.ReplyTo == question.Id) is { } answer)
                    {
                        res = new AskResponse(question, answer);
                    }
                }
                if (res.Answer is not { } reply)
                {
                    throw new CliException(ErrorCodes.WaitTimeout,
                        $"Nessuna risposta alla domanda [{question.Id}] entro {seconds} s. La domanda resta inviata: " +
                        $"controlla più tardi con `team thread {question.Thread}`.", new() { ["questionId"] = question.Id });
                }
                ctx.Printer.Result(res, () => ctx.Printer.Line(Printer.Format(reply).TrimEnd('\n')));
            }
            return 0;
        });
        command.Add(to);
        command.Add(text);
        command.Add(wait);
        command.Add(thread);
        return command;
    }

    private static Command Answer(CommandFactory f)
    {
        var id = new Argument<string>("questionId") { Description = "Id della domanda" };
        var text = new Argument<string>("testo") { Description = "Risposta" };
        var command = f.Create("answer", "Rispondi a una domanda (type answer, reply-to la domanda)", async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var question = await api.GetMessageAsync(project.Id, ctx.Parse.GetValue(id)!, ct);
                if (question.Type != MessageType.Question)
                {
                    throw new CliException(ErrorCodes.ValidationError,
                        $"Il messaggio [{question.Id}] è di tipo {Printer.Lower(question.Type)}, non una domanda: usa `team send --reply-to`.",
                        new() { ["field"] = "questionId" });
                }
                var message = await api.SendAsync(project.Id, new SendMessageRequest
                {
                    To = [question.From],
                    Type = MessageType.Answer,
                    Body = ctx.Parse.GetValue(text)!,
                    Thread = question.Thread,
                    ReplyTo = question.Id,
                }, ct);
                ctx.Printer.Result(message, () => ctx.Printer.Line($"Risposta [{message.Id}] inviata a {question.From}  thread={message.Thread}"));
            }
            return 0;
        });
        command.Add(id);
        command.Add(text);
        return command;
    }
}
