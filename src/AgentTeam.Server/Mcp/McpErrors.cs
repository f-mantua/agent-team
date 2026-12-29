using System.Text.Json;
using AgentTeam.Contracts;
using AgentTeam.Core.Domain;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentTeam.Server.Mcp;

/// <summary>
/// Tool results: success = the DTO's JSON (TeamJson); error = isError with the JSON of
/// TeamErrorDto, with the same codes as REST and CLI (contracts/errors.md).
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
    /// tools/call filter: argument binding errors (unknown enum, invalid JSON,
    /// missing required parameter) become validation_error instead of the SDK's generic error.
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

    /// <summary>Explains which argument is wrong using the tool's schema (missing required ones, values outside the enum).</summary>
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
                        return Validation($"Missing required parameter: '{name}'.", tool, name);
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
                        return Validation($"Invalid value for '{name}': '{value.GetString()}'. Allowed values: {string.Join(", ", allowed)}.",
                            tool, name);
                    }
                }
            }
        }
        return Validation($"Invalid parameters: {reason}", tool, null);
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
        Content = [new TextContentBlock { Text = SecretRedaction.Clean(JsonSerializer.Serialize(error, TeamJson.Options)) }],
    };
}
