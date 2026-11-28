using System.Text.Json.Nodes;
using AgentTeam.Contracts;

namespace AgentTeam.Core.Domain;

/// <summary>
/// Errore di dominio con codice stabile (contracts/errors.md). I servizi del Core lo lanciano;
/// gli adapter (REST, MCP, CLI) lo traducono nella propria forma.
/// </summary>
public sealed class TeamException : Exception
{
    public TeamException(string code, string message, JsonObject? details = null) : base(message)
    {
        Code = code;
        Details = details;
    }

    public string Code { get; }
    public JsonObject? Details { get; }

    public TeamErrorDto ToDto() => new() { Code = Code, Message = Message, Details = Details?.DeepClone().AsObject() };

    public static TeamException Validation(string message, params (string Key, JsonNode? Value)[] details) =>
        new(ErrorCodes.ValidationError, message, ToObject(details));

    public static TeamException NotFound(string code, string message, params (string Key, JsonNode? Value)[] details) =>
        new(code, message, ToObject(details));

    public static TeamException Conflict(string code, string message, params (string Key, JsonNode? Value)[] details) =>
        new(code, message, ToObject(details));

    public static TeamException Of(string code, string message, params (string Key, JsonNode? Value)[] details) =>
        new(code, message, ToObject(details));

    private static JsonObject? ToObject((string Key, JsonNode? Value)[] details)
    {
        if (details.Length == 0)
        {
            return null;
        }
        var obj = new JsonObject();
        foreach (var (key, value) in details)
        {
            obj[key] = value;
        }
        return obj;
    }
}
