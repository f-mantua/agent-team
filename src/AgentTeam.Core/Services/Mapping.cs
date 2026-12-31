using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>Domain → DTO conversions, shared by all adapters (parity across surfaces).</summary>
public static class Mapping
{
    public static ProjectDto ToDto(this Project p) => new()
    {
        Id = p.Id,
        Name = p.Name,
        RootPath = p.RootPath,
        Board = new BoardConfigDto
        {
            Provider = p.BoardProvider,
            Settings = p.BoardSettings.Count == 0 ? null : new Dictionary<string, string>(p.BoardSettings),
        },
        CreatedAt = p.CreatedAt,
    };

    public static RefDto ToDto(this MessageRef r) => new() { Kind = r.Kind, Value = r.Value, Pushed = r.Pushed, Note = r.Note };

    public static MessageRef ToDomain(this RefDto r) => new(r.Kind, r.Value, r.Pushed, r.Note);

    public static MessageDto ToDto(this Message m, Receipt? forReader = null, IReadOnlyList<Receipt>? forSender = null) => new()
    {
        Id = m.Id,
        ProtocolVersion = m.ProtocolVersion,
        ProjectId = m.ProjectId,
        From = m.From,
        To = m.ToRaw,
        Recipients = m.Recipients,
        Type = m.Type,
        Thread = m.Thread,
        ReplyTo = m.ReplyTo,
        Priority = m.Priority,
        Body = m.Body,
        Refs = [.. m.Refs.Select(r => r.ToDto())],
        IdempotencyKey = m.IdempotencyKey,
        CreatedAt = m.CreatedAt,
        ExpiresAt = m.ExpiresAt,
        InPlaceOf = m.InPlaceOf,
        Receipt = forReader is null ? null : new ReceiptDto { DeliveredAt = forReader.DeliveredAt, AckedAt = forReader.AckedAt },
        Receipts = forSender?.Select(r => new ReceiptDto { Agent = r.Agent, DeliveredAt = r.DeliveredAt, AckedAt = r.AckedAt }).ToList(),
    };
}
