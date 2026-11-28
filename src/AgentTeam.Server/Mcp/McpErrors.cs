using System.Text.Json;
using AgentTeam.Contracts;
using AgentTeam.Core.Domain;
using ModelContextProtocol.Protocol;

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
