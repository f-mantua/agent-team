using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>Questions that wait for the answer (FR-013): question → answer with replyTo.</summary>
public sealed class QuestionService(ITeamStore store, TimeProvider time, IInboxNotifier notifier, MessagingService messaging)
{
    public const int MaxTimeoutSeconds = 120;

    public async Task<AskResponse> AskAsync(Agent caller, AskRequest request, CancellationToken ct = default)
    {
        if (request.TimeoutSeconds is < 1 or > MaxTimeoutSeconds)
        {
            throw TeamException.Validation($"timeoutSeconds must be between 1 and {MaxTimeoutSeconds}.", ("field", "timeoutSeconds"));
        }
        var question = (await messaging.SendAsync(caller, new SendMessageRequest
        {
            To = [request.To],
            Type = MessageType.Question,
            Body = request.Body,
            Thread = request.Thread,
        }, ct)).Message;

        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(request.TimeoutSeconds), time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        while (true)
        {
            var signal = notifier.WaitForSignalAsync(caller.ProjectId, caller.Name, linked.Token);
            var answer = await FindAnswerAsync(caller, question.Id, ct);
            if (answer is not null)
            {
                await linked.CancelAsync();
                await signal.ContinueWith(_ => { }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                return new AskResponse(question, answer);
            }
            try
            {
                await signal;
            }
            catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                return new AskResponse(question, null);
            }
        }
    }

    public async Task<MessageDto> AnswerAsync(Agent caller, string questionId, string body, CancellationToken ct = default)
    {
        var question = await store.ReadAsync(s => s.Messages.GetAsync(caller.ProjectId, questionId), ct)
            ?? throw TeamException.NotFound(ErrorCodes.MessageNotFound, $"Question '{questionId}' does not exist.", ("questionId", questionId));
        if (question.Type != MessageType.Question)
        {
            throw TeamException.Validation($"Message '{questionId}' is not a question.", ("field", "questionId"));
        }
        return (await messaging.SendAsync(caller, new SendMessageRequest
        {
            To = [question.From],
            Type = MessageType.Answer,
            Body = body,
            Thread = question.Thread,
            ReplyTo = question.Id,
        }, ct)).Message;
    }

    private async Task<MessageDto?> FindAnswerAsync(Agent caller, string questionId, CancellationToken ct)
    {
        var replies = await store.ReadAsync(s => s.Messages.ListRepliesAsync(caller.ProjectId, questionId), ct);
        var answer = replies.FirstOrDefault(m => m.Type == MessageType.Answer);
        return answer is null ? null : await messaging.GetAsync(caller, answer.Id, ct);
    }
}
