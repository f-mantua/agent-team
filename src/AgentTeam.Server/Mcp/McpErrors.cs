using System.Text.Json;
using AgentTeam.Contracts;
using AgentTeam.Core.Domain;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentTeam.Server.Mcp;

/// <summary>
/// Risultati dei tool: successo = JSON del DTO (TeamJson); errore = isError con il JSON di
/// TeamErrorDto, con gli stessi codici di REST e CLI (contracts/errors.md).
/// </summary>
public static class McpErrors
{
    public static async Task<CallToolResult> RunAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return Ok(await action());
        }
        catch (TeamException ex)
        {
            return Error(ex.ToDto());
        }
    }

    /// <summary>
    /// Filtro di tools/call: gli errori di binding degli argomenti (enum sconosciuto, JSON non valido,
    /// parametro obbligatorio mancante) diventano validation_error invece dell'errore generico dell'SDK.
    /// </summary>
    public static McpRequestHandler<CallToolRequestParams, CallToolResult> Filter(McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        async (request, ct) =>
        {
            try
            {
                return await next(request, ct);
            }
            catch (TeamException ex)
            {
                return Error(ex.ToDto());
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException)
            {
                return InvalidArguments(request, ex.Message);
            }
        };

    /// <summary>Spiega quale argomento non va usando lo schema del tool (obbligatori mancanti, valori fuori enum).</summary>
    private static CallToolResult InvalidArguments(RequestContext<CallToolRequestParams> request, string reason)
    {
        var tool = request.Params?.Name;
        var args = request.Params?.Arguments ?? new Dictionary<string, JsonElement>();
        if ((request.MatchedPrimitive as McpServerTool)?.ProtocolTool.InputSchema is { ValueKind: JsonValueKind.Object } schema)
        {
            if (schema.TryGetProperty("required", out var required))
            {
                foreach (var name in required.EnumerateArray().Select(r => r.GetString()!))
                {
                    if (!args.ContainsKey(name))
                    {
                        return Validation($"Parametro obbligatorio mancante: '{name}'.", tool, name);
                    }
                }
            }
            if (schema.TryGetProperty("properties", out var properties))
            {
                foreach (var (name, value) in args)
                {
                    if (properties.TryGetProperty(name, out var property) && EnumValues(property) is { Count: > 0 } allowed
                        && value.ValueKind == JsonValueKind.String && !allowed.Contains(value.GetString()!))
                    {
                        return Validation($"Valore non valido per '{name}': '{value.GetString()}'. Valori ammessi: {string.Join(", ", allowed)}.",
                            tool, name);
                    }
                }
            }
        }
        return Validation($"Parametri non validi: {reason}", tool, null);
    }

    private static List<string> EnumValues(JsonElement schema)
    {
        var values = new List<string>();
        Collect(schema);
        return values;

        void Collect(JsonElement node)
        {
            if (node.ValueKind != JsonValueKind.Object)
            {
                return;
            }
            foreach (var prop in node.EnumerateObject())
            {
                if (prop.Name == "enum" && prop.Value.ValueKind == JsonValueKind.Array)
                {
                    values.AddRange(prop.Value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!));
                }
                else if (prop.Value.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in prop.Value.EnumerateArray())
                    {
                        Collect(item);
                    }
                }
                else if (prop.Name is not "properties" and not "items")
                {
                    Collect(prop.Value);
                }
            }
        }
    }

    private static CallToolResult Validation(string message, string? tool, string? field)
    {
        var details = new System.Text.Json.Nodes.JsonObject();
        if (tool is not null)
        {
            details["tool"] = tool;
        }
        if (field is not null)
        {
            details["field"] = field;
        }
        return Error(new TeamErrorDto { Code = ErrorCodes.ValidationError, Message = message, Details = details });
    }

    public static CallToolResult Ok<T>(T value) => new()
    {
        Content = [new TextContentBlock { Text = JsonSerializer.Serialize(value, TeamJson.Options) }],
    };

    public static CallToolResult Error(TeamErrorDto error) => new()
    {
        IsError = true,
        Content = [new TextContentBlock { Text = JsonSerializer.Serialize(error, TeamJson.Options) }],
    };
}
