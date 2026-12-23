using System.Text.Json;
using AgentTeam.Contracts;
using Microsoft.AspNetCore.TestHost;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace AgentTeam.Server.Tests.Mcp;

/// <summary>The SDK's MCP client connected to the TestServer over Streamable HTTP.</summary>
public static class McpTestClient
{
    private sealed record Link(TestApp App, string Project, HttpClient Http);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<McpClient, Link> Links = new();

    public static async Task<McpClient> ConnectMcpAsync(this TestApp app, string projectId)
    {
        var http = app.App.GetTestClient();
        var endpoint = new Uri(http.BaseAddress!, Routes.Fill(Routes.Mcp, ("projectId", projectId)));
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = endpoint, TransportMode = HttpTransportMode.StreamableHttp },
            http, loggerFactory: null, ownsHttpClient: true);
        var client = await McpClient.CreateAsync(transport, cancellationToken: TestContext.Current.CancellationToken);
        Links.Add(client, new(app,projectId,http));
        return client;
    }

    public static Task<CallToolResult> CallAsync(this McpClient client, string tool, object? args = null)
    {
        var dict = args is null
            ? new Dictionary<string, object?>()
            : JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(args, TeamJson.Options), TeamJson.Options)!;
        return client.CallToolAsync(tool, dict, cancellationToken: TestContext.Current.CancellationToken).AsTask();
    }

    /// <summary>Calls `join` and checks that it succeeds.</summary>
    public static async Task<JoinResponse> JoinMcpAsync(this McpClient client, string name, string role = "dev", string? team = null)
    {
        var link = Links.GetValue(client, _ => throw new InvalidOperationException());
        var key = (link.Project, name.ToLowerInvariant());
        var old = link.App.Tokens.GetValueOrDefault(key);
        var invitation = old == null ? await link.App.InviteAsync(link.Project,name,role,team) : null;
        if (old != null) link.Http.DefaultRequestHeaders.Authorization = new("Bearer",old);
        var res = await client.CallAsync(McpToolNames.Join, new { name, role, cliKind = "claude", team, invitation });
        var joined = res.Ok<JoinResponse>();
        link.App.Tokens[key] = joined.Token;
        return joined;
    }

    /// <summary>Project with two MCP sessions already bound: dev-1 (dev) and tester (tester).</summary>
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
        Assert.True(result.IsError is null or false, $"Tool returned an error: {result.Text()}");
        return JsonSerializer.Deserialize<T>(result.Text(), TeamJson.Options)!;
    }

    public static TeamErrorDto Error(this CallToolResult result, string code)
    {
        Assert.True(result.IsError, $"Expected error {code}, got: {result.Text()}");
        var error = JsonSerializer.Deserialize<TeamErrorDto>(result.Text(), TeamJson.Options)!;
        Assert.Equal(code, error.Code);
        Assert.False(string.IsNullOrWhiteSpace(error.Message));
        return error;
    }
}
