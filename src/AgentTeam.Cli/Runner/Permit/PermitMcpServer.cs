using System.Text.Json;
using System.Text.Json.Nodes;
using AgentTeam.Contracts;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentTeam.Cli.Runner.Permit;

/// <summary>
/// `team permit --mcp` (contracts/permit.md): a stdio MCP server with one tool, `approve`, that Claude Code calls
/// through `--permission-prompt-tool mcp__team-permit__approve` for actions its allowed tools do not cover.
/// </summary>
public static class PermitMcpServer
{
    public const string ServerName = "team-permit";
    public const string ToolName = "approve";

    static readonly JsonElement InputSchema = JsonDocument.Parse("""
        {"type":"object",
         "properties":{
           "tool_name":{"type":"string","description":"Tool Claude wants to use"},
           "input":{"type":"object","description":"Its input"},
           "tool_use_id":{"type":"string"}},
         "required":["tool_name","input"]}
        """).RootElement.Clone();

    static readonly Tool ApproveTool = new()
    {
        Name = ToolName,
        Description = "Asks the human (team permit) whether the agent may use a tool; returns allow or deny.",
        InputSchema = InputSchema,
    };

    /// <summary>Serves MCP on <paramref name="input"/>/<paramref name="output"/> until the client closes the input.</summary>
    public static async Task RunAsync(
        Stream input, Stream output, Func<CancellationToken, Task<PermitSession>> open, string cwd, CancellationToken ct)
    {
        var options = new McpServerOptions
        {
            ServerInfo = new Implementation { Name = ServerName, Version = BuildInfo.Version },
            Handlers = new McpServerHandlers
            {
                ListToolsHandler = (_, _) => ValueTask.FromResult(new ListToolsResult { Tools = [ApproveTool] }),
                CallToolHandler = async (request, token) => await CallAsync(request.Params, open, cwd, token),
            },
        };
        await using var transport = new StreamServerTransport(input, output, ServerName);
        await using var server = McpServer.Create(transport, options);
        await server.RunAsync(ct);
    }

    static async Task<CallToolResult> CallAsync(
        CallToolRequestParams? call, Func<CancellationToken, Task<PermitSession>> open, string cwd, CancellationToken ct)
    {
        if (call?.Name != ToolName)
            return new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = $"Unknown tool '{call?.Name}'." }] };
        var args = call.Arguments;
        var tool = args is not null && args.TryGetValue("tool_name", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
        var toolInput = args is not null && args.TryGetValue("input", out var i) ? i : JsonDocument.Parse("{}").RootElement;
        JsonObject verdictJson;
        if (string.IsNullOrEmpty(tool))
        {
            verdictJson = PermitSession.Deny("team permit: tool_name is missing");
        }
        else
        {
            PermitSession? session = null;
            try
            {
                session = await open(ct);
                var verdict = await session.DecideAsync(new PermitRequest(tool, PermitSession.ArgumentsOf(toolInput), cwd), ct);
                verdictJson = verdict.Allowed
                    ? new JsonObject { ["behavior"] = "allow", ["updatedInput"] = JsonNode.Parse(toolInput.GetRawText()) }
                    : PermitSession.Deny(verdict.Message);
                if (verdict.AfterReply is { } after)
                {
                    // After the reply (PR #14 second review): the notice runs on its own, bounded, then closes the session.
                    var owned = session;
                    session = null;
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await after();
                        }
                        finally
                        {
                            owned.Dispose();
                        }
                    }, CancellationToken.None);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                verdictJson = PermitSession.Deny($"team permit failed: {ex.Message}");
            }
            finally
            {
                session?.Dispose();
            }
        }
        return new CallToolResult { Content = [new TextContentBlock { Text = verdictJson.ToJsonString() }] };
    }
}
