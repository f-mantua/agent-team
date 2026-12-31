using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>Which questions a credential may answer: a session any, an answer link (007) and a write link (012) one kind each.</summary>
public enum AnswerScope { Any, ToHuman, BetweenAgents }

/// <summary>Questions that wait for the answer (FR-013): question → answer with replyTo.</summary>
public sealed class QuestionService(ITeamStore store, TimeProvider time, IInboxNotifier notifier, MessagingService messaging,
    EventService events)
{
    public const int MaxTimeoutSeconds = 120;

    /// <summary>012: how long the board lists a question between agents that nobody answered.</summary>
    public static readonly TimeSpan ListedFor = TimeSpan.FromDays(7);

    /// <summary>
    /// 007 (the server's expiry sweep): tells the boards about the questions whose expiresAt has passed and that nothing
    /// else closed: one question.closed event (state expired) per question, once. Between agents, only those the board
    /// lists (012). Returns how many.
    /// </summary>
    public async Task<int> AnnounceExpiredAsync(CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        var recorded = await store.WriteAsync(async s =>
        {
            var due = await s.Questions.ExpiredToAnnounceAsync(now, now - ListedFor);
            var list = new List<TeamEvent>();
            foreach (var q in due)
            {
                list.Add(await events.RecordAsync(s, q.ProjectId, "system", EventKinds.QuestionClosed, q.Id,
                    new { questionId = q.Id, state = "expired" }));
            }
            return list;
        }, ct);
        events.Publish(recorded);
        return recorded.Count;
    }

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

    /// <param name="scope">What the caller's credential may answer; outside it, <c>human_only</c>.</param>
    public async Task<MessageDto> AnswerAsync(Agent caller, string questionId, string body, AnswerScope scope = AnswerScope.Any,
        CancellationToken ct = default)
    {
        var (found, betweenAgents) = await store.ReadAsync(async s =>
            await s.Messages.GetAsync(caller.ProjectId, questionId) is { } q ? (q, await AnswerRule.IsBetweenAgentsAsync(s, q)) : (null, false), ct);
        var question = found
            ?? throw TeamException.NotFound(ErrorCodes.MessageNotFound, $"Question '{questionId}' does not exist.", ("questionId", questionId));
        if (question.Type != MessageType.Question)
        {
            throw TeamException.Validation($"Message '{questionId}' is not a question.", ("field", "questionId"));
        }
        if (scope == AnswerScope.ToHuman && !question.Recipients.Contains(Names.HumanAgent))
        {
            throw TeamException.Of(ErrorCodes.HumanOnly, "An answer link answers only questions addressed to the human.");
        }
        if (scope == AnswerScope.BetweenAgents && !betweenAgents)
        {
            throw TeamException.Of(ErrorCodes.HumanOnly, "A write link answers only questions between agents.");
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
