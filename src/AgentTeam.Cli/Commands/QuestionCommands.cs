using System.CommandLine;
using AgentTeam.Cli.Client;
using AgentTeam.Cli.Output;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>`team ask` (a question that waits for the answer) and `team answer`.</summary>
public static class QuestionCommands
{
    public static IEnumerable<Command> Build(CommandFactory f)
    {
        yield return Ask(f);
        yield return Answer(f);
    }

    private static Command Ask(CommandFactory f)
    {
        var to = new Argument<string>("to") { Description = "Recipient of the question" };
        var text = new Argument<string>("question") { Description = "Question text" };
        var wait = new Option<int>("--wait") { Description = "Seconds to wait for the answer (default 300)", DefaultValueFactory = _ => 300 };
        var thread = new Option<string?>("--thread") { Description = "Thread (default: the question id)" };
        var command = f.Create("ask", "Ask a question and wait for the answer; exits 10 if none arrives in time", async (ctx, ct) =>
        {
            var seconds = ctx.Parse.GetValue(wait);
            if (seconds < 1)
            {
                throw new CliException(ErrorCodes.ValidationError, "--wait must be at least 1 second.", new() { ["field"] = "wait" });
            }
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var time = ctx.Env.Time;
                // Monotonic clock: a wall-clock adjustment (NTP, WSL resync) must not shorten or extend the wait.
                var start = time.GetTimestamp();
                var total = TimeSpan.FromSeconds(seconds);
                // A single POST questions (the question must be sent only once), lasting at most MaxAskPerCall.
                var first = WaitCommand.NextPollSeconds(total - time.GetElapsedTime(start), ctx.Env.MaxAskPerCall);
                var res = await api.AskAsync(project.Id, new AskRequest
                {
                    To = ctx.Parse.GetValue(to)!,
                    Body = ctx.Parse.GetValue(text)!,
                    Thread = ctx.Parse.GetValue(thread),
                    TimeoutSeconds = Math.Max(1, first),
                }, ct);
                var question = res.Question;
                // Then poll the question's thread until an answer with replyTo = question arrives.
                while (res.Answer is null && time.GetElapsedTime(start) < total)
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
                        $"No answer to question [{question.Id}] within {seconds} s. The question stays sent: " +
                        $"check later with `team thread {question.Thread}`.", new() { ["questionId"] = question.Id });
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
        var id = new Argument<string>("questionId") { Description = "Question id" };
        var text = new Argument<string>("text") { Description = "Answer" };
        var command = f.Create("answer", "Answer a question (type answer, reply-to the question)", async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var (question, message) = await SendAnswerAsync(api, project.Id, ctx.Parse.GetValue(id)!, ctx.Parse.GetValue(text)!, ct);
                ctx.Printer.Result(message, () => ctx.Printer.Line($"Answer [{message.Id}] sent to {question.From}{Printer.InPlaceOf(message, " ")}  thread={message.Thread}"));
            }
            return 0;
        });
        command.Add(id);
        command.Add(text);
        return command;
    }

    /// <summary>
    /// `team answer`: answers question <paramref name="questionId"/> (type answer, to its sender, same thread, reply-to
    /// it). Also the console's y/n (006 T023). <c>validation_error</c> if the message is not a question.
    /// </summary>
    public static async Task<(MessageDto Question, MessageDto Answer)> SendAnswerAsync(TeamApiClient api, string projectId,
        string questionId, string text, CancellationToken ct)
    {
        var question = await api.GetMessageAsync(projectId, questionId, ct);
        if (question.Type != MessageType.Question)
        {
            throw new CliException(ErrorCodes.ValidationError,
                $"Message [{question.Id}] is of type {Printer.Lower(question.Type)}, not a question: use `team send --reply-to`.",
                new() { ["field"] = "questionId" });
        }
        var message = await api.SendAsync(projectId, new SendMessageRequest
        {
            To = [question.From],
            Type = MessageType.Answer,
            Body = text,
            Thread = question.Thread,
            ReplyTo = question.Id,
        }, ct);
        return (question, message);
    }
}
