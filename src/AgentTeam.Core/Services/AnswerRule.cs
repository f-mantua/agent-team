using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>
/// Who may still answer a question, and when it closes for the boards. Runs inside the write that stores the answer, so
/// two answers at once leave exactly one. Questions to the human: 007 (research R6). Questions between agents:
/// specs/012-answer-for-agent/data-model.md.
/// </summary>
internal sealed class AnswerRule(TimeProvider time, EventService events)
{
    /// <summary>How much of the first answer the message of a refusal shows; its details have all of it.</summary>
    private const int ShownAnswer = 500;

    /// <summary>Sent by an agent, not to the human, and not the question of a permission request, whatever its thread says.</summary>
    public static async Task<bool> IsBetweenAgentsAsync(IStoreSession s, Message question) =>
        AmongAgents(question) && await s.Permissions.FindByLeadQuestionAsync(question.ProjectId, question.Id) is null;

    /// <summary>
    /// Throws when <paramref name="caller"/> may not answer <paramref name="question"/> any more. Else the names of the agents
    /// the answer replaces, or null when it replaces nobody.
    /// </summary>
    public async Task<IReadOnlyList<string>?> CheckAsync(IStoreSession s, Agent caller, Message question, IReadOnlyList<string> recipients)
    {
        if (!AmongAgents(question))
        {
            if (caller.IsHuman && ToHuman(question))
            {
                RequireOpen(question, await RepliesAsync(s, question), ByHuman);
            }
            return null;
        }
        if (!caller.IsHuman)
        {
            if (question.Recipients.Contains(caller.Name) && (await RepliesAsync(s, question)).FirstOrDefault(ByHuman) is { } decided)
            {
                throw AlreadyAnswered(question, decided);
            }
            return null;
        }
        if (await s.Permissions.FindByLeadQuestionAsync(question.ProjectId, question.Id) is { } permission)
        {
            throw TeamException.Validation(
                $"This is permission request {permission.Id}: use team permission approve {permission.Id}, or deny.",
                ("field", "questionId"), ("permissionId", permission.Id));
        }
        var asker = NameOf(question.From);
        if (!recipients.Contains(asker))
        {
            throw TeamException.Validation($"The answer to question {question.Id} goes to {question.From}.", ("field", "to"));
        }
        if (await s.Agents.GetAsync(question.ProjectId, asker) is not { LeftAt: null })
        {
            throw TeamException.NotFound(ErrorCodes.RecipientNotFound,
                $"{question.From} left the team: there is nobody to answer. Nothing was sent.",
                ("addresses", new System.Text.Json.Nodes.JsonArray(question.From)));
        }
        RequireOpen(question, await RepliesAsync(s, question), a => a.Type == MessageType.Answer);
        var replaced = question.Recipients.Where(r => r != asker).ToList();
        return replaced.Count == 0 ? null : replaced;
    }

    /// <summary>
    /// The question.closed event (data { questionId, state }) when the reply just stored closed its question, so every open
    /// board drops it without polling; else null. To the human: the human's answer or the asker's expiry notice. Between
    /// agents: the first answer in time, or the notice.
    /// </summary>
    public async Task<TeamEvent?> RecordClosedAsync(IStoreSession s, Agent caller, Message reply, Message? question)
    {
        if (question is not { Type: MessageType.Question } || !(ToHuman(question) ? ByHuman(reply) || IsNotice(question, reply)
            : (reply.Type == MessageType.Answer || IsNotice(question, reply)) && await ClosesBetweenAgentsAsync(s, question, reply)))
        {
            return null;
        }
        var state = reply.Type == MessageType.Answer ? "answered" : "expired";
        return await events.RecordAsync(s, caller.ProjectId, caller.Name, EventKinds.QuestionClosed, question.Id,
            new { questionId = question.Id, state });
    }

    private static async Task<bool> ClosesBetweenAgentsAsync(IStoreSession s, Message question, Message reply) =>
        // After its time the sweep closes it, as expired.
        !(reply.CreatedAt >= question.ExpiresAt)
        && !(await RepliesAsync(s, question)).Any(r => r.Id != reply.Id && (r.Type == MessageType.Answer || IsNotice(question, r)))
        && await IsBetweenAgentsAsync(s, question);

    /// <summary>
    /// The question has neither an answer that counts nor ended. already_answered carries who answered, when and what;
    /// question_expired carries the expiresAt or the id of the expiry notice.
    /// </summary>
    private void RequireOpen(Message question, IReadOnlyList<Message> replies, Func<Message, bool> counts)
    {
        if (replies.FirstOrDefault(counts) is { } answered)
        {
            throw AlreadyAnswered(question, answered);
        }
        if (replies.FirstOrDefault(r => IsNotice(question, r)) is { } notice)
        {
            throw Expired(question, question.ExpiresAt ?? notice.CreatedAt, ("noticeId", notice.Id));
        }
        if (question.ExpiresAt is { } expiresAt && time.GetUtcNow() >= expiresAt)
        {
            throw Expired(question, expiresAt, ("expiresAt", expiresAt.ToString("O")));
        }
    }

    private static TeamException AlreadyAnswered(Message question, Message answer) => TeamException.Conflict(ErrorCodes.AlreadyAnswered,
        $"question {question.Id} was already answered by {answer.From} at {answer.CreatedAt:u}: {SingleLine.Quote(answer.Body, ShownAnswer)}",
        ("questionId", question.Id), ("answeredBy", answer.From), ("answeredAt", answer.CreatedAt.ToString("O")), ("answer", answer.Body));

    private static TeamException Expired(Message question, DateTimeOffset at, (string, System.Text.Json.Nodes.JsonNode?) detail) =>
        TeamException.Conflict(ErrorCodes.QuestionExpired, $"question {question.Id} expired at {at:u}{DeniedNote(question)}.",
            ("questionId", question.Id), detail);

    private static string DeniedNote(Message question) =>
        ToHuman(question) && question.Thread.StartsWith("perm-", StringComparison.Ordinal) ? " (permission denied)" : "";

    private static bool ToHuman(Message question) => question.Recipients.Contains(Names.HumanAgent);

    private static bool AmongAgents(Message question) => !ToHuman(question) && question.From != Names.HumanAgent;

    private static bool ByHuman(Message reply) => reply.Type == MessageType.Answer && reply.From == Names.HumanAgent;

    private static bool IsNotice(Message question, Message reply) =>
        reply.Type == MessageType.Status && reply.From == question.From && reply.Body == ExpiryNotice.Body(question.Id);

    private static string NameOf(string address) => address.Split('@')[0];

    private static Task<IReadOnlyList<Message>> RepliesAsync(IStoreSession s, Message question) =>
        s.Messages.ListRepliesAsync(question.ProjectId, question.Id);
}
