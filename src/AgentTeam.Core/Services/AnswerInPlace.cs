using System.Text.Json;
using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>
/// What an answer in an agent's place changes for the agents it replaces (specs/012-answer-for-agent/data-model.md): the
/// question is off their list, and a notice says so without waking them.
/// </summary>
internal sealed class AnswerInPlace(TimeProvider time, IIdGenerator ids, EventService events)
{
    private const int ShownAnswer = 1000;
    private const int ShownQuestion = 300;

    /// <summary>The largest list of notices handed out at once, as JSON: it shares the prompt with the turn's messages.</summary>
    private const int MaxListBytes = 16 * 1024;

    /// <summary>Inside the write that stores <paramref name="answer"/>. Returns the events to publish.</summary>
    public async Task<IReadOnlyList<TeamEvent>> TellReplacedAsync(IStoreSession s, Message answer, Message question, Dictionary<string, Agent> agents)
    {
        var now = time.GetUtcNow();
        var recorded = new List<TeamEvent>();
        foreach (var recipient in question.Recipients)
        {
            foreach (var id in await s.Messages.AckAsync(question.ProjectId, recipient, [question.Id], now))
            {
                recorded.Add(await events.RecordAsync(s, question.ProjectId, "system", EventKinds.MessageAcked, id));
            }
        }
        var told = answer.InPlaceOf!.Where(name => agents[name].LeftAt is null).ToList();
        if (told.Count > 0)
        {
            var notice = new Message(ids.NewId(), answer.ProjectId, answer.From, [.. told.Select(name => agents[name].Address)], told,
                MessageType.Info, answer.Thread, question.Id, Priority.Normal, Body(answer, question), [], null, now)
            {
                NoWake = true,
                InPlaceOf = answer.InPlaceOf,
            };
            await s.Messages.InsertAsync(notice);
            recorded.Add(await events.RecordAsync(s, notice.ProjectId, Names.HumanAgent, EventKinds.MessageSent, notice.Id,
                MessagingService.ToDto(notice, agents)));
        }
        return recorded;
    }

    /// <summary>The asker's words come last and quoted, so they cannot pass for the human's.</summary>
    private static string Body(Message answer, Message question) =>
        $"The human answered in your place. Nothing to do. Answer: {SingleLine.Quote(answer.Body, ShownAnswer)}. " +
        $"Question [{question.Id}] from {question.From}, in the asker's words: {SingleLine.Quote(question.Body, ShownQuestion)}";

    /// <summary>The notices <paramref name="agent"/> was not told yet, oldest first, as many as fit and at least one.</summary>
    public static async Task<IReadOnlyList<MessageDto>> WaitingAsync(IStoreSession s, Agent agent, Dictionary<string, Agent> agents)
    {
        var list = new List<MessageDto>();
        var bytes = 2; // []
        foreach (var item in await s.Messages.ListForRecipientAsync(agent.ProjectId, agent.Name, unackedOnly: true))
        {
            if (!item.Message.IsNotice || item.Receipt.DeliveredAt is not null)
            {
                continue;
            }
            var dto = MessagingService.ToDto(item.Message, agents, forReader: item.Receipt);
            bytes += JsonSerializer.SerializeToUtf8Bytes(dto, TeamJson.Options).Length + 1;
            if (list.Count > 0 && bytes > MaxListBytes)
            {
                break;
            }
            list.Add(dto);
        }
        return list;
    }
}
