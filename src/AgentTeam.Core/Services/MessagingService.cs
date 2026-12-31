using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

public sealed record SendResult(MessageDto Message, bool Created);

/// <summary>
/// Messages: sending, inbox, ack, wait, threads (docs/protocol/v1.md §3–§6, data-model.md Message and Receipt).
/// Envelope rules are in <see cref="MessageRules"/>, address resolution in <see cref="AddressResolver"/>.
/// </summary>
public sealed class MessagingService(ITeamStore store, TimeProvider time, IIdGenerator ids, IInboxNotifier notifier, EventService events, SessionPolicy sessions)
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Project, string Name), bool> quietReaders = new();
    private readonly AnswerRule answers = new(time, events);
    private readonly AnswerInPlace inPlace = new(time, ids, events);

    public Task<SendResult> SendAsync(Agent caller, SendMessageRequest request, CancellationToken ct = default) =>
        SendCoreAsync(caller, request, false, ct);

    // Task changes commit separately from their notifications. Reserve capacity before the change.
    internal void ReserveNotification(Agent caller) => sessions.CountMessage(caller);

    internal Task<SendResult> NotifyAsync(Agent caller, SendMessageRequest request) =>
        SendCoreAsync(caller, request, true, default);

    private async Task<SendResult> SendCoreAsync(Agent caller, SendMessageRequest request, bool reserved, CancellationToken ct)
    {
        MessageRules.Validate(request);
        if (request.NoWake == true && request.Type != MessageType.Info)
            throw TeamException.Validation("Only info messages support noWake.");
        MessageRules.ValidateExpiresAt(request, time.GetUtcNow());
        var key = string.IsNullOrWhiteSpace(request.IdempotencyKey) ? null : request.IdempotencyKey.Trim();

        var outcome = await store.WriteAsync(async s =>
        {
            if (key is not null && await s.Messages.FindByIdempotencyKeyAsync(caller.ProjectId, caller.Address, key) is { } existing)
            {
                return (Dto: ToDto(existing, await AgentsByNameAsync(s, caller.ProjectId)), Sent: (Sent?)null);
            }
            var sent = await InsertAsync(s, caller, request, reserved);
            return (sent.Dto, Sent: (Sent?)sent);
        }, ct);

        if (outcome.Sent is { } created)
        {
            Publish(created);
        }
        return new SendResult(outcome.Dto, outcome.Sent is not null);
    }

    /// <summary>A message inserted inside a write, to be published with <see cref="Publish"/> after the commit.</summary>
    internal sealed record Sent(Message Message, MessageDto Dto, IReadOnlyList<TeamEvent> Events);

    /// <summary>
    /// The send path inside the caller's write (resolution, replyTo rules, insert, message.sent event): other services
    /// use it to send a message atomically with their own changes. The request must already be validated.
    /// </summary>
    internal async Task<Sent> InsertAsync(IStoreSession s, Agent caller, SendMessageRequest request, bool reserved = false)
    {
        MessageRules.CheckSender(caller, request.Type);
        var thread = string.IsNullOrWhiteSpace(request.Thread) ? null : request.Thread.Trim();
        var key = string.IsNullOrWhiteSpace(request.IdempotencyKey) ? null : request.IdempotencyKey.Trim();
        var agents = await AgentsByNameAsync(s, caller.ProjectId);
        var recipients = await AddressResolver.ResolveAsync(s, caller, [.. request.To.Select(Address.Parse)], agents);

        if (request.NoWake == true && recipients.Any(r => !quietReaders.ContainsKey((caller.ProjectId, r))))
            throw TeamException.Validation("All recipients must first connect with a quiet-info capable runner.");
        Message? original = null;
        IReadOnlyList<string>? inPlaceOf = null;
        if (request.ReplyTo is not null)
        {
            original = await s.Messages.GetAsync(caller.ProjectId, request.ReplyTo)
                ?? throw TeamException.NotFound(ErrorCodes.MessageNotFound,
                    $"Message '{request.ReplyTo}' given in replyTo does not exist.", ("replyTo", request.ReplyTo));
            if (request.Type == MessageType.Answer && original.Type != MessageType.Question)
            {
                throw TeamException.Validation("An 'answer' must reply (replyTo) to a message of type 'question'.",
                    ("field", "replyTo"));
            }
            if (request.Type == MessageType.Answer)
            {
                inPlaceOf = await answers.CheckAsync(s, caller, original, recipients);
            }
        }
        else if (request.Type == MessageType.Answer)
        {
            throw TeamException.Validation("An 'answer' requires replyTo with the question's id.", ("field", "replyTo"));
        }

        var id = ids.NewId();
        var message = new Message(id, caller.ProjectId, caller.Address,
            [.. request.To.Select(t => t.Trim().ToLowerInvariant())], recipients, request.Type,
            thread ?? id, request.ReplyTo, request.Priority ?? Priority.Normal, request.Body,
            [.. (request.Refs ?? []).Select(r => r.ToDomain())], key, time.GetUtcNow())
        {
            NoWake = request.NoWake == true,
            ExpiresAt = request.ExpiresAt,
            InPlaceOf = inPlaceOf,
        };
        if (!reserved) sessions.CountMessage(caller);
        await s.Messages.InsertAsync(message);
        var dto = ToDto(message, agents);
        var e = await events.RecordAsync(s, caller.ProjectId, caller.Name, EventKinds.MessageSent, id, dto);
        var recorded = new List<TeamEvent> { e };
        if (await answers.RecordClosedAsync(s, caller, message, original) is { } closed)
        {
            recorded.Add(closed);
        }
        if (inPlaceOf is not null)
        {
            recorded.AddRange(await inPlace.TellReplacedAsync(s, message, original!, agents));
        }
        return new Sent(message, dto, recorded);
    }

    /// <summary>
    /// After the commit: publishes the events and wakes up the waits of the message's recipients, not of the agents an
    /// answer replaces.
    /// </summary>
    internal void Publish(Sent sent)
    {
        events.Publish(sent.Events);
        foreach (var r in sent.Message.Recipients)
        {
            notifier.Signal(sent.Message.ProjectId, r);
        }
    }

    /// <param name="ack">If true, also acknowledges the returned messages (read + ack in one step).</param>
    public Task<IReadOnlyList<MessageDto>> InboxAsync(Agent caller, bool unackedOnly = true, int limit = 50, bool ack = false,
        CancellationToken ct = default, bool managed = false) =>
        ReadAsync(caller, unackedOnly, limit, ack, onlyNew: false, ct, managed);

    private async Task<IReadOnlyList<MessageDto>> ReadAsync(Agent caller, bool unackedOnly, int limit, bool ack, bool onlyNew,
        CancellationToken ct, bool managed)
    {
        if (managed) quietReaders[(caller.ProjectId, caller.Name)] = true;
        limit = Math.Clamp(limit, 1, 500);
        var now = time.GetUtcNow();
        var (items, agents, recorded) = await store.WriteAsync(async s =>
        {
            var all = (await s.Messages.ListForRecipientAsync(caller.ProjectId, caller.Name, unackedOnly))
                .Where(i => (!managed || !i.Receipt.NoWake) && (!onlyNew || i.Receipt.DeliveredAt is null)
                    // A notice needs no acknowledgement: it is told once.
                    && !(unackedOnly && i.Message.IsNotice && i.Receipt.DeliveredAt is not null));
            var page = all.OrderBy(i => i.Message.Type == MessageType.Directive ? 0 : 1)
                .ThenByDescending(i => i.Message.Priority)
                .ThenBy(i => i.Message.Id, StringComparer.Ordinal)
                .Take(limit)
                .ToList();
            var undelivered = page.Where(i => i.Receipt.DeliveredAt is null).Select(i => i.Message.Id).ToList();
            if (undelivered.Count > 0)
            {
                await s.Messages.MarkDeliveredAsync(caller.ProjectId, caller.Name, undelivered, now);
            }
            var marked = page.Select(i => i.Receipt.DeliveredAt is null ? i with { Receipt = i.Receipt with { DeliveredAt = now } } : i).ToList();
            var evs = new List<TeamEvent>();
            if (ack)
            {
                var acked = await s.Messages.AckAsync(caller.ProjectId, caller.Name, [.. marked.Select(i => i.Message.Id)], now);
                foreach (var id in acked)
                {
                    evs.Add(await events.RecordAsync(s, caller.ProjectId, caller.Name, EventKinds.MessageAcked, id));
                }
                marked = [.. marked.Select(i => acked.Contains(i.Message.Id) ? i with { Receipt = i.Receipt with { AckedAt = now } } : i)];
            }
            return (marked, await AgentsByNameAsync(s, caller.ProjectId), evs);
        }, ct);
        events.Publish(recorded);
        return [.. items.Select(i => ToDto(i.Message, agents, forReader: i.Receipt))];
    }

    /// <summary>012: the caller's waiting notices, for its runner to put in the next prompt. Changes nothing: the caller acknowledges.</summary>
    public Task<IReadOnlyList<MessageDto>> NoticesAsync(Agent caller, CancellationToken ct = default) =>
        store.ReadAsync(async s => await AnswerInPlace.WaitingAsync(s, caller, await AgentsByNameAsync(s, caller.ProjectId)), ct);

    public async Task<IReadOnlyList<string>> AckAsync(Agent caller, IReadOnlyList<string> messageIds, CancellationToken ct = default)
    {
        if (messageIds.Count == 0)
        {
            return [];
        }
        var (acked, recorded) = await store.WriteAsync(async s =>
        {
            var done = await s.Messages.AckAsync(caller.ProjectId, caller.Name, messageIds, time.GetUtcNow());
            var evs = new List<TeamEvent>();
            foreach (var id in done)
            {
                evs.Add(await events.RecordAsync(s, caller.ProjectId, caller.Name, EventKinds.MessageAcked, id));
            }
            return (done, evs);
        }, ct);
        events.Publish(recorded);
        return acked;
    }

    public async Task<MessageDto> GetAsync(Agent caller, string messageId, CancellationToken ct = default)
    {
        var (message, receipts, agents) = await store.ReadAsync(async s =>
        {
            var m = await s.Messages.GetAsync(caller.ProjectId, messageId);
            return (m, m is null ? [] : await s.Messages.GetReceiptsAsync(caller.ProjectId, messageId),
                await AgentsByNameAsync(s, caller.ProjectId));
        }, ct);

        var isSender = message?.From == caller.Address;
        var mine = receipts.FirstOrDefault(r => r.Agent == caller.Name);
        if (message is null || (!isSender && mine is null && !caller.IsHuman))
        {
            throw TeamException.NotFound(ErrorCodes.MessageNotFound, $"Message '{messageId}' not found.", ("messageId", messageId));
        }
        return ToDto(message, agents, forReader: mine, forSender: isSender || caller.IsHuman ? receipts : null);
    }

    /// <summary>
    /// Waits until at least one new message (never delivered before) arrives and returns only those,
    /// or until the timeout expires (empty list). Acknowledges nothing.
    /// </summary>
    public async Task<IReadOnlyList<MessageDto>> WaitAsync(Agent caller, TimeSpan timeout, CancellationToken ct = default, bool managed = false)
    {
        if (managed) quietReaders[(caller.ProjectId, caller.Name)] = true;
        using var timeoutCts = new CancellationTokenSource(timeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        while (true)
        {
            // Registering before checking avoids losing a signal that arrives in the meantime.
            var signal = notifier.WaitForSignalAsync(caller.ProjectId, caller.Name, linked.Token);
            // Wakes up only for never-delivered messages: those already seen but not acknowledged stay in
            // the inbox but do not wake the agent again (no loop if the ack is forgotten). A notice wakes nobody.
            var fresh = await store.ReadAsync(async s =>
                (await s.Messages.ListForRecipientAsync(caller.ProjectId, caller.Name, unackedOnly: true))
                    .Any(i => (!managed || !i.Receipt.NoWake) && !i.Message.IsNotice && i.Receipt.DeliveredAt is null), ct);
            if (fresh)
            {
                await linked.CancelAsync();
                await signal.ContinueWith(_ => { }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                return await ReadAsync(caller, unackedOnly: true, limit: 50, ack: false, onlyNew: true, ct, managed);
            }
            try
            {
                await signal;
            }
            catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                return [];
            }
        }
    }

    /// <summary>
    /// The thread in id order; with <paramref name="replyTo"/> (server 0.3), only its messages replying to that message,
    /// read through the reply_to index instead of the whole thread (T-14: permit polls the answers to its question).
    /// </summary>
    public async Task<IReadOnlyList<MessageDto>> GetThreadAsync(Agent caller, string thread, CancellationToken ct = default, string? replyTo = null)
    {
        Names.ValidateThread(thread);
        if (replyTo is not null && string.IsNullOrWhiteSpace(replyTo))
        {
            // An empty or blank filter is a client bug, not 'no filter' (architect, T-14 QA; pr-t14 review 3).
            throw TeamException.Of(ErrorCodes.ValidationError, "replyTo must not be empty.", ("field", "replyTo"));
        }
        var (messages, agents) = await store.ReadAsync(async s =>
            (replyTo is null
                ? await s.Messages.ListThreadAsync(caller.ProjectId, thread)
                : [.. (await s.Messages.ListRepliesAsync(caller.ProjectId, replyTo)).Where(m => m.Thread == thread)],
             await AgentsByNameAsync(s, caller.ProjectId)), ct);
        return [.. messages.Select(m => ToDto(m, agents))];
    }

    // ---------- internals ----------

    private static async Task<Dictionary<string, Agent>> AgentsByNameAsync(IStoreSession s, string projectId) =>
        (await s.Agents.ListAsync(projectId)).ToDictionary(a => a.Name);

    internal static MessageDto ToDto(Message m, Dictionary<string, Agent> agents, Receipt? forReader = null, IReadOnlyList<Receipt>? forSender = null) =>
        m.ToDto(forReader, forSender) with
        {
            Recipients = Addresses(m.Recipients, agents),
            InPlaceOf = m.InPlaceOf is null ? null : Addresses(m.InPlaceOf, agents),
        };

    private static List<string> Addresses(IReadOnlyList<string> names, Dictionary<string, Agent> agents) =>
        [.. names.Select(n => agents.TryGetValue(n, out var a) ? a.Address : n)];
}
