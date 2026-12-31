using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.TestSupport;

/// <summary>The question queries of <see cref="InMemoryTeamStore"/>, over its messages, events and permission requests.</summary>
internal sealed class InMemoryQuestions(IReadOnlyList<Message> messages, IReadOnlyList<TeamEvent> events, InMemoryPermissions permissions)
    : IQuestionRepository
{
    public Task<IReadOnlyList<Message>> OpenToHumanAsync(string projectId, DateTimeOffset now) =>
        Ordered(Open(projectId, now).Where(q => ToHuman(q) && !Replies(q).Any(a => a.Type == MessageType.Answer && a.From == Names.HumanAgent)));

    public async Task<(IReadOnlyList<Message> Questions, int Older)> OpenBetweenAgentsAsync(string projectId, DateTimeOffset now, DateTimeOffset since)
    {
        var open = Open(projectId, now)
            .Where(q => BetweenAgents(q) && !Replies(q).Any(a => a.Type == MessageType.Answer || q.Recipients.Contains(a.From.Split('@')[0])))
            .ToLookup(q => q.CreatedAt >= since);
        return (await Ordered(open[true]), open[false].Count());
    }

    public Task<IReadOnlyList<Message>> ExpiredToAnnounceAsync(DateTimeOffset now, DateTimeOffset since) =>
        Ordered(messages.Where(q => q.Type == MessageType.Question && q.ExpiresAt <= now
            && (ToHuman(q) || (q.CreatedAt >= since && BetweenAgents(q)))
            && !Replies(q).Any(a => IsNotice(a, q)
                || (a.Type == MessageType.Answer && (ToHuman(q) ? a.From == Names.HumanAgent : a.CreatedAt < q.ExpiresAt)))
            && !events.Any(e => e.ProjectId == q.ProjectId && e.Kind == EventKinds.QuestionClosed && e.SubjectId == q.Id)));

    /// <summary>The project's questions that have not ended.</summary>
    private IEnumerable<Message> Open(string projectId, DateTimeOffset now) =>
        messages.Where(q => q.ProjectId == projectId && q.Type == MessageType.Question && (q.ExpiresAt is null || q.ExpiresAt > now)
            && !Replies(q).Any(a => IsNotice(a, q)));

    private IEnumerable<Message> Replies(Message question) =>
        messages.Where(a => a.ProjectId == question.ProjectId && a.ReplyTo == question.Id);

    private static bool IsNotice(Message reply, Message question) =>
        reply.Type == MessageType.Status && reply.From == question.From && reply.Body == ExpiryNotice.Body(question.Id);

    private static bool ToHuman(Message question) => question.Recipients.Contains(Names.HumanAgent);

    private bool BetweenAgents(Message question) =>
        !ToHuman(question) && question.From != Names.HumanAgent && permissions.FindByLeadQuestion(question.ProjectId, question.Id) is null;

    private static Task<IReadOnlyList<Message>> Ordered(IEnumerable<Message> found) =>
        Task.FromResult<IReadOnlyList<Message>>([.. found.OrderBy(m => m.Id, StringComparer.Ordinal)]);
}
