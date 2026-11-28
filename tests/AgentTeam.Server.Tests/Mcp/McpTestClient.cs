using System.Text.Json;
using AgentTeam.Contracts;
using Microsoft.AspNetCore.TestHost;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace AgentTeam.Server.Tests.Mcp;

/// <summary>Client MCP dell'SDK collegato al TestServer via Streamable HTTP.</summary>
public static class McpTestClient
{
    public static async Task<McpClient> ConnectMcpAsync(this TestApp app, string projectId)
    {
        var http = app.App.GetTestClient();
        var endpoint = new Uri(http.BaseAddress!, Routes.Fill(Routes.Mcp, ("projectId", projectId)));
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = endpoint, TransportMode = HttpTransportMode.StreamableHttp },
            http, loggerFactory: null, ownsHttpClient: true);
        return await McpClient.CreateAsync(transport, cancellationToken: TestContext.Current.CancellationToken);
    }

    public static Task<CallToolResult> CallAsync(this McpClient client, string tool, object? args = null)
    {
        var dict = args is null
            ? new Dictionary<string, object?>()
            : JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(args, TeamJson.Options), TeamJson.Options)!;
        return client.CallToolAsync(tool, dict, cancellationToken: TestContext.Current.CancellationToken).AsTask();
    }

    /// <summary>Chiama `join` e verifica il successo.</summary>
    public static async Task<JoinResponse> JoinMcpAsync(this McpClient client, string name, string role = "dev", string? team = null)
    {
        var res = await client.CallAsync(McpToolNames.Join, new { name, role, cliKind = "claude", team });
        return res.Ok<JoinResponse>();
    }

    /// <summary>Progetto con due sessioni MCP già legate: dev-1 (dev) e tester (tester).</summary>
    public static async Task<(string Pid, McpClient Dev, McpClient Tester)> TwoAgentsAsync(this TestApp app)
    {
        var pid = (await app.InitProjectAsync()).Project.Id;
        var dev = await app.ConnectMcpAsync(pid);
        var tester = await app.ConnectMcpAsync(pid);
        await dev.JoinMcpAsync("dev-1");
        await tester.JoinMcpAsync("tester", role: "tester");
        return (pid, dev, tester);
    }

    public static string Text(this CallToolResult result) =>
        string.Concat(result.Content.OfType<TextContentBlock>().Select(t => t.Text));

    public static T Ok<T>(this CallToolResult result)
    {
        Assert.True(result.IsError is null or false, $"Tool in errore: {result.Text()}");
        return JsonSerializer.Deserialize<T>(result.Text(), TeamJson.Options)!;
    }

    public static TeamErrorDto Error(this CallToolResult result, string code)
    {
        Assert.True(result.IsError, $"Atteso errore {code}, ottenuto: {result.Text()}");
        var error = JsonSerializer.Deserialize<TeamErrorDto>(result.Text(), TeamJson.Options)!;
        Assert.Equal(code, error.Code);
        Assert.False(string.IsNullOrWhiteSpace(error.Message));
        return error;
    }
}
