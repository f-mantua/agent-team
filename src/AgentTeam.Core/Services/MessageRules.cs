using System.Text;
using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>Limits and validation of a message envelope (docs/protocol/v1.md §3).</summary>
public static class MessageRules
{
    public const int MaxBodyBytes = 64 * 1024;
    public const int MaxRecipients = 50;
    public const int MaxRefs = 50;

    /// <summary>
    /// A <c>directive</c> overrides any other work (protocol §3), so only the human may send one: an agent, a lead
    /// included, relays an instruction as an ordinary message. This keeps one manipulated agent from commanding the team.
    /// </summary>
    public static void CheckSender(Agent caller, MessageType type)
    {
        if (type == MessageType.Directive && !caller.IsHuman)
        {
            throw TeamException.Of(ErrorCodes.DirectiveForbidden,
                "Only the human can send a 'directive'. To pass on an instruction, send it as an ordinary message " +
                "(for example --type task --priority urgent); if the human asked you directly, they can send it themselves.",
                ("field", "type"));
        }
    }

    /// <summary>007 (protocol 1.2): expiresAt exists only on a `question` and must lie after <paramref name="now"/>.</summary>
    public static void ValidateExpiresAt(SendMessageRequest r, DateTimeOffset now)
    {
        if (r.ExpiresAt is not { } expiresAt)
        {
            return;
        }
        if (r.Type != MessageType.Question)
        {
            throw TeamException.Validation("expiresAt is only valid on a 'question'.", ("field", "expiresAt"));
        }
        if (expiresAt <= now)
        {
            throw TeamException.Validation("expiresAt must be after the moment the question is sent.", ("field", "expiresAt"));
        }
    }

    public static void Validate(SendMessageRequest r)
    {
        if (r.To is null || r.To.Count == 0)
        {
            throw TeamException.Validation("Specify at least one recipient in 'to'.", ("field", "to"));
        }
        if (r.To.Count > MaxRecipients)
        {
            throw TeamException.Validation($"At most {MaxRecipients} recipients.", ("field", "to"));
        }
        if (r.Body is null)
        {
            throw TeamException.Validation("The 'body' field is required.", ("field", "body"));
        }
        if (Encoding.UTF8.GetByteCount(r.Body) > MaxBodyBytes)
        {
            throw TeamException.Of(ErrorCodes.MessageTooLarge,
                "The text exceeds 64 KB: share large content via a reference to a file or commit.", ("field", "body"));
        }
        if (!string.IsNullOrWhiteSpace(r.Thread))
        {
            Names.ValidateThread(r.Thread.Trim());
        }
        var refs = r.Refs ?? [];
        if (refs.Count > MaxRefs || refs.Any(x => string.IsNullOrEmpty(x.Value) || x.Value.Length > 2048 || x.Note?.Length > 500))
        {
            throw TeamException.Validation("Invalid refs: at most 50, value 1-2048 characters, note ≤ 500.", ("field", "refs"));
        }
        CheckRefsSingleLine(refs);
        if (r.IdempotencyKey?.Length > 128)
        {
            throw TeamException.Validation("idempotencyKey: at most 128 characters.", ("field", "idempotencyKey"));
        }
        SingleLine.Check(r.IdempotencyKey, "idempotencyKey");
    }

    /// <summary>A ref's value and note are single-line (protocol §2a), in messages and in tasks.</summary>
    public static void CheckRefsSingleLine(IEnumerable<RefDto>? refs)
    {
        foreach (var x in refs ?? [])
        {
            SingleLine.Check(x.Value, "refs");
            SingleLine.Check(x.Note, "refs");
        }
    }
}
