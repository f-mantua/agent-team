using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Abstractions;

/// <summary>
/// Which `question` messages still wait for an answer. A question ends with its ExpiresAt, or with an expiry notice: a
/// `status` from the asker saying "permission question &lt;id&gt; expired: denied".
/// </summary>
public interface IQuestionRepository
{
    /// <summary>
    /// 007: the questions addressed to `human` that have not ended at <paramref name="now"/> and that `human` did not answer,
    /// oldest first. An answer from another agent does not close them.
    /// </summary>
    Task<IReadOnlyList<Message>> OpenToHumanAsync(string projectId, DateTimeOffset now);

    /// <summary>
    /// 012: the questions between agents (not from or to `human`, and not the question of a permission request) that have not
    /// ended at <paramref name="now"/>, that nobody answered and to which no recipient replied in any other way. Those sent
    /// since <paramref name="since"/>, oldest first, and how many are older.
    /// </summary>
    Task<(IReadOnlyList<Message> Questions, int Older)> OpenBetweenAgentsAsync(string projectId, DateTimeOffset now, DateTimeOffset since);

    /// <summary>
    /// The expiry sweep, every project: the questions to `human`, and those between agents sent since
    /// <paramref name="since"/>, whose ExpiresAt is at or before <paramref name="now"/>, that nothing closed before and that
    /// no `question.closed` event names yet.
    /// </summary>
    Task<IReadOnlyList<Message>> ExpiredToAnnounceAsync(DateTimeOffset now, DateTimeOffset since);
}
