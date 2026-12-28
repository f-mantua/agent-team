using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgentTeam.Contracts;

// 010: permission requests (specs/010-permission-delegation/contracts/permissions-api.md).

/// <summary>Where a request goes first, as `team permit` classified it; the server may only make it stricter.</summary>
public enum PermissionRoute { Lead, Human }

/// <summary>
/// Exactly "lead" or "human". The usual enum converter also takes numbers and lists of names, and 0 is `Lead`: a value
/// nobody meant would reach the lead.
/// </summary>
public sealed class PermissionRouteConverter : JsonConverter<PermissionRoute>
{
    public override PermissionRoute Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        (reader.TokenType == JsonTokenType.String ? reader.GetString() : null) switch
        {
            "lead" => PermissionRoute.Lead,
            "human" => PermissionRoute.Human,
            _ => throw new JsonException("route must be 'lead' or 'human'."),
        };

    public override void Write(Utf8JsonWriter writer, PermissionRoute value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value switch
        {
            PermissionRoute.Lead => "lead",
            PermissionRoute.Human => "human",
            _ => throw new JsonException("route must be 'lead' or 'human'."),
        });
}

/// <summary>Lead, Undo and Human are open; the others are final.</summary>
public enum PermissionState { Lead, Undo, Human, Allowed, Denied, Blocked }

/// <summary>Escalate is for leads only, Block for the human only.</summary>
public enum PermissionVerdict { Approve, Deny, Escalate, Block }

public sealed record CreatePermissionRequest
{
    public required string Tool { get; init; }
    /// <summary>The whole action on one line, never cut.</summary>
    public required string Request { get; init; }
    [JsonConverter(typeof(PermissionRouteConverter))] // on the property: on the type, the options' converter would win
    public required PermissionRoute Route { get; init; }
    /// <summary>Why it takes this route.</summary>
    public required string Reason { get; init; }
    /// <summary>The escalation category that matched, if any.</summary>
    public string? Category { get; init; }
    public int LeadMinutes { get; init; } = 5;
    public int UndoSeconds { get; init; } = 30;
    public int HumanMinutes { get; init; } = 15;
}

public sealed record AnswerPermissionRequest
{
    public required PermissionVerdict Verdict { get; init; }
    /// <summary>Required from a lead.</summary>
    public string? Reason { get; init; }
}

public sealed record PermissionAnswerDto(string By, PermissionVerdict Verdict, string? Reason, DateTimeOffset At);

public sealed record PermissionDto
{
    public required string Id { get; init; }
    /// <summary>Address of the agent that asks.</summary>
    public required string Agent { get; init; }
    public required string Tool { get; init; }
    public required string Request { get; init; }
    public string? Category { get; init; }
    public required string RouteReason { get; init; }
    /// <summary>The agent's task in doing, e.g. "T-43 Title".</summary>
    public string? Task { get; init; }
    public required PermissionState State { get; init; }
    public DateTimeOffset? LeadUntil { get; init; }
    public DateTimeOffset? UndoUntil { get; init; }
    public DateTimeOffset? HumanUntil { get; init; }
    /// <summary>The question to the human, once asked.</summary>
    public string? QuestionId { get; init; }
    public IReadOnlyList<PermissionAnswerDto> Answers { get; init; } = [];
    /// <summary>What the agent is told when the action was denied or blocked.</summary>
    public string? Message { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? ClosedAt { get; init; }
}
