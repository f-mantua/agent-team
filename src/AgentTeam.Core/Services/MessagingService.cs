using System.Text;
using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

public sealed record SendResult(MessageDto Message, bool Created);

/// <summary>
/// Messaggi: invio con risoluzione degli indirizzi, inbox, ack, attesa, thread
/// (docs/protocol/v1.md §3–§6, data-model.md Message e Receipt).
/// </summary>
public sealed class MessagingService(ITeamStore store, TimeProvider time, IIdGenerator ids, IInboxNotifier notifier, EventService events)
{
    public const int MaxBodyBytes = 64 * 1024;
    public const int MaxRecipients = 50;
    public const int MaxRefs = 50;

    public async Task<SendResult> SendAsync(Agent caller, SendMessageRequest request, CancellationToken ct = default)
    {
        Validate(request);
        var thread = string.IsNullOrWhiteSpace(request.Thread) ? null : request.Thread.Trim();
        var key = string.IsNullOrWhiteSpace(request.IdempotencyKey) ? null : request.IdempotencyKey.Trim();
        var addresses = request.To.Select(Address.Parse).ToList();

        var outcome = await store.WriteAsync(async s =>
        {
            if (key is not null && await s.Messages.FindByIdempotencyKeyAsync(caller.ProjectId, caller.Address, key) is { } existing)
            {
                return (Message: existing, Agents: await AgentsByNameAsync(s, caller.ProjectId), Created: false, Event: (TeamEvent?)null);
            }

            var agents = await AgentsByNameAsync(s, caller.ProjectId);
            var recipients = await ResolveAsync(s, caller, addresses, agents);

            if (request.ReplyTo is not null)
            {
                var original = await s.Messages.GetAsync(caller.ProjectId, request.ReplyTo)
                    ?? throw TeamException.NotFound(ErrorCodes.MessageNotFound,
                        $"Il messaggio '{request.ReplyTo}' indicato in replyTo non esiste.", ("replyTo", request.ReplyTo));
                if (request.Type == MessageType.Answer && original.Type != MessageType.Question)
                {
                    throw TeamException.Validation("Un 'answer' deve rispondere (replyTo) a un messaggio di tipo 'question'.",
                        ("field", "replyTo"));
                }
            }
            else if (request.Type == MessageType.Answer)
            {
                throw TeamException.Validation("Un 'answer' richiede replyTo con l'id della domanda.", ("field", "replyTo"));
            }

            var id = ids.NewId();
            var message = new Message(id, caller.ProjectId, caller.Address,
                [.. request.To.Select(t => t.Trim().ToLowerInvariant())], recipients, request.Type,
                thread ?? id, request.ReplyTo, request.Priority ?? Priority.Normal, request.Body,
                [.. (request.Refs ?? []).Select(r => r.ToDomain())], key, time.GetUtcNow());
            await s.Messages.InsertAsync(message);
            var dto = ToDto(message, agents);
            var e = await events.RecordAsync(s, caller.ProjectId, caller.Name, EventKinds.MessageSent, id, dto);
            return (Message: message, Agents: agents, Created: true, Event: (TeamEvent?)e);
        }, ct);

        if (outcome.Created)
        {
            events.Publish([outcome.Event!]);
            foreach (var r in outcome.Message.Recipients)
            {
                notifier.Signal(caller.ProjectId, r);
            }
        }
        return new SendResult(ToDto(outcome.Message, outcome.Agents), outcome.Created);
    }

    /// <param name="ack">Se true conferma anche i messaggi restituiti (lettura + ack in un passo).</param>
    public Task<IReadOnlyList<MessageDto>> InboxAsync(Agent caller, bool unackedOnly = true, int limit = 50, bool ack = false,
        CancellationToken ct = default) =>
        ReadAsync(caller, unackedOnly, limit, ack, onlyNew: false, ct);

    private async Task<IReadOnlyList<MessageDto>> ReadAsync(Agent caller, bool unackedOnly, int limit, bool ack, bool onlyNew,
        CancellationToken ct)
    {
        limit = Math.Clamp(limit, 1, 500);
        var now = time.GetUtcNow();
        var (items, agents, recorded) = await store.WriteAsync(async s =>
        {
            var all = (await s.Messages.ListForRecipientAsync(caller.ProjectId, caller.Name, unackedOnly))
                .Where(i => !onlyNew || i.Receipt.DeliveredAt is null);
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
            throw TeamException.NotFound(ErrorCodes.MessageNotFound, $"Messaggio '{messageId}' non trovato.", ("messageId", messageId));
        }
        return ToDto(message, agents, forReader: mine, forSender: isSender || caller.IsHuman ? receipts : null);
    }

    /// <summary>
    /// Attende finché arriva almeno un messaggio nuovo (mai consegnato prima) e restituisce solo quelli,
    /// oppure scade il timeout (lista vuota). Non conferma nulla.
    /// </summary>
    public async Task<IReadOnlyList<MessageDto>> WaitAsync(Agent caller, TimeSpan timeout, CancellationToken ct = default)
    {
        using var timeoutCts = new CancellationTokenSource(timeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        while (true)
        {
            // Registrarsi prima di controllare evita di perdere un segnale arrivato nel frattempo.
            var signal = notifier.WaitForSignalAsync(caller.ProjectId, caller.Name, linked.Token);
            // Si sveglia solo per messaggi mai consegnati: quelli già visti e non confermati restano in
            // inbox ma non risvegliano di nuovo l'agente (niente loop se si dimentica l'ack).
            var fresh = await store.ReadAsync(async s =>
                (await s.Messages.ListForRecipientAsync(caller.ProjectId, caller.Name, unackedOnly: true)).Any(i => i.Receipt.DeliveredAt is null), ct);
            if (fresh)
            {
                await linked.CancelAsync();
                await signal.ContinueWith(_ => { }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                return await ReadAsync(caller, unackedOnly: true, limit: 50, ack: false, onlyNew: true, ct);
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

    public async Task<IReadOnlyList<MessageDto>> GetThreadAsync(Agent caller, string thread, CancellationToken ct = default)
    {
        Names.ValidateThread(thread);
        var (messages, agents) = await store.ReadAsync(async s =>
            (await s.Messages.ListThreadAsync(caller.ProjectId, thread), await AgentsByNameAsync(s, caller.ProjectId)), ct);
        return [.. messages.Select(m => ToDto(m, agents))];
    }

    // ---------- interni ----------

    private static void Validate(SendMessageRequest r)
    {
        if (r.To is null || r.To.Count == 0)
        {
            throw TeamException.Validation("Indica almeno un destinatario in 'to'.", ("field", "to"));
        }
        if (r.To.Count > MaxRecipients)
        {
            throw TeamException.Validation($"Al massimo {MaxRecipients} destinatari.", ("field", "to"));
        }
        if (r.Body is null)
        {
            throw TeamException.Validation("Il campo 'body' è obbligatorio.", ("field", "body"));
        }
        if (Encoding.UTF8.GetByteCount(r.Body) > MaxBodyBytes)
        {
            throw TeamException.Of(ErrorCodes.MessageTooLarge,
                "Il testo supera 64 KB: condividi i contenuti grandi con un riferimento a file o commit.", ("field", "body"));
        }
        if (!string.IsNullOrWhiteSpace(r.Thread))
        {
            Names.ValidateThread(r.Thread.Trim());
        }
        var refs = r.Refs ?? [];
        if (refs.Count > MaxRefs || refs.Any(x => string.IsNullOrEmpty(x.Value) || x.Value.Length > 2048 || x.Note?.Length > 500))
        {
            throw TeamException.Validation("Riferimenti non validi: massimo 50, valore 1-2048 caratteri, nota ≤ 500.", ("field", "refs"));
        }
        if (r.IdempotencyKey?.Length > 128)
        {
            throw TeamException.Validation("idempotencyKey: massimo 128 caratteri.", ("field", "idempotencyKey"));
        }
    }

    private static async Task<Dictionary<string, Agent>> AgentsByNameAsync(IStoreSession s, string projectId) =>
        (await s.Agents.ListAsync(projectId)).ToDictionary(a => a.Name);

    /// <summary>Risolve gli indirizzi in nomi di agenti (docs/protocol/v1.md §4).</summary>
    private static async Task<IReadOnlyList<string>> ResolveAsync(IStoreSession s, Agent caller, IReadOnlyList<Address> addresses,
        Dictionary<string, Agent> agents)
    {
        var result = new List<string>();
        var missing = new List<string>();
        var canBroadcastAnywhere = caller.IsHuman || caller.Role == Roles.Lead;

        foreach (var address in addresses)
        {
            switch (address.Kind)
            {
                case AddressKind.Human:
                    result.Add(Names.HumanAgent);
                    break;
                case AddressKind.Agent:
                    if (agents.TryGetValue(address.Name!, out var a) && !a.IsHuman && (address.Team is null || a.Team == address.Team))
                    {
                        result.Add(a.Name);
                    }
                    else
                    {
                        missing.Add(address.ToString());
                    }
                    break;
                case AddressKind.TeamLead:
                    var leadTeam = await s.Teams.GetAsync(caller.ProjectId, address.Team!);
                    if (leadTeam?.Lead is { } lead && agents.ContainsKey(lead))
                    {
                        result.Add(lead);
                    }
                    else
                    {
                        missing.Add(address.ToString());
                    }
                    break;
                case AddressKind.Team:
                    var team = await s.Teams.GetAsync(caller.ProjectId, address.Team!);
                    if (team is null)
                    {
                        missing.Add(address.ToString());
                        break;
                    }
                    if (team.Name != caller.Team && !canBroadcastAnywhere)
                    {
                        throw Forbidden(address);
                    }
                    result.AddRange(agents.Values.Where(x => x.Team == team.Name && IsBroadcastTarget(x, caller)).Select(x => x.Name));
                    break;
                case AddressKind.All:
                    if (!canBroadcastAnywhere)
                    {
                        throw Forbidden(address);
                    }
                    result.AddRange(agents.Values.Where(x => IsBroadcastTarget(x, caller)).Select(x => x.Name));
                    break;
            }
        }

        if (missing.Count > 0)
        {
            throw TeamException.NotFound(ErrorCodes.RecipientNotFound,
                $"Destinatari non trovati: {string.Join(", ", missing)}.",
                ("addresses", new System.Text.Json.Nodes.JsonArray([.. missing.Select(m => (System.Text.Json.Nodes.JsonNode?)m)])));
        }
        var distinct = result.Distinct().ToList();
        if (distinct.Count == 0)
        {
            throw TeamException.Validation("Nessun destinatario: il messaggio non arriverebbe a nessuno.", ("field", "to"));
        }
        return distinct;
    }

    // I broadcast raggiungono gli agenti attivi, non il mittente e non l'umano (che vede tutto con team watch).
    private static bool IsBroadcastTarget(Agent x, Agent caller) => !x.IsHuman && x.Name != caller.Name && x.LeftAt is null;

    private static TeamException Forbidden(Address address) => TeamException.Of(ErrorCodes.BroadcastForbidden,
        $"Non puoi scrivere a '{address}': puoi scrivere al tuo team; per gli altri team o per tutti scrivi al tuo lead o a 'human'.",
        ("address", address.ToString()));

    private static MessageDto ToDto(Message m, Dictionary<string, Agent> agents, Receipt? forReader = null, IReadOnlyList<Receipt>? forSender = null) =>
        m.ToDto(forReader, forSender) with
        {
            Recipients = [.. m.Recipients.Select(r => agents.TryGetValue(r, out var a) ? a.Address : r)],
        };
}
