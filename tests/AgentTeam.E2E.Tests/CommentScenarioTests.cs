using System.Text.Json;
using AgentTeam.Contracts;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace AgentTeam.E2E.Tests;

/// <summary>
/// 002 US3 (spec "Task comments", quickstart.md): the human comments on a task from the CLI while the assignee waits;
/// the assignee is woken by the `comment`, replies via MCP and the human receives the reply. Every surface lists the
/// same two comments.
/// </summary>
public class CommentScenarioTests
{
    [Fact]
    public async Task Human_comment_wakes_the_assignee_who_replies_via_mcp_and_every_surface_lists_both()
    {
        await using var h = await E2EHarness.StartAsync();
        var dir = h.NewProjectDir("library");
        var pid = await h.InitProjectAsync(dir, "library", ("dev-1", "dev"));
        var task = (await h.TeamAsync(dir, "--as", "human", "--json", "task", "add", "ISBN validation", "--assign", "dev-1")).Json<TaskDto>();

        // dev-1 has handled the assignment message and waits in the background (`team wait`), the human comments from the CLI.
        Assert.Equal(0, (await h.TeamAsync(dir, "--as", "dev-1", "ack", "--all")).ExitCode);
        var devWait = h.TeamAsync(dir, "--as", "dev-1", "--json", "wait", "--timeout", "20");
        await Task.Delay(200);
        var human = (await h.TeamAsync(dir, "--as", "human", "--json", "task", "comment", task.Number,
            "Please also cover the empty ISBN case")).Json<TaskCommentDto>();

        var woke = Assert.Single((await devWait).Json<List<MessageDto>>());
        Assert.Equal(human.MessageId, woke.Id);
        Assert.Equal(MessageType.Comment, woke.Type);
        Assert.Equal($"task-{task.Number}", woke.Thread);
        Assert.Contains("Please also cover the empty ISBN case", woke.Body, StringComparison.Ordinal);
        Assert.Equal(0, (await h.TeamAsync(dir, "--as", "dev-1", "ack", woke.Id)).ExitCode);

        // dev-1 replies through MCP.
        await using var mcp = await ConnectMcpAsync(h, pid);
        await CallAsync(mcp, McpToolNames.Join, new { name = "dev-1", role = "dev", cliKind = "claude" });
        var reply = JsonSerializer.Deserialize<TaskCommentDto>(
            await CallAsync(mcp, McpToolNames.AddComment, new { task = task.Number, body = "Done in a1b2c3d, test added." }),
            TeamJson.Options)!;
        Assert.Equal("dev-1", reply.Author);
        Assert.Equal(["human"], reply.Recipients);

        // The human receives the reply.
        var inbox = (await h.TeamAsync(dir, "--as", "human", "--json", "inbox")).Json<List<MessageDto>>();
        var received = Assert.Single(inbox, m => m.Id == reply.MessageId);
        Assert.Equal(MessageType.Comment, received.Type);
        Assert.Equal($"task-{task.Number}", received.Thread);

        // REST, MCP and CLI list the same two comments.
        using var rest = h.Http(h.Token(pid, "human"));
        var viaRest = await E2EHarness.ReadAsync<List<TaskCommentDto>>(
            await rest.GetAsync(Routes.Fill(Routes.TaskComments, ("projectId", pid), ("taskId", task.Number))));
        var viaMcp = JsonSerializer.Deserialize<List<TaskCommentDto>>(
            await CallAsync(mcp, McpToolNames.ListComments, new { task = task.Number }), TeamJson.Options)!;
        var viaCli = (await h.TeamAsync(dir, "--as", "human", "--json", "task", "comments", task.Number)).Json<List<TaskCommentDto>>();

        Assert.Equal([human.Id, reply.Id], viaRest.Select(c => c.Id));
        Assert.Equal(["human", "dev-1"], viaRest.Select(c => c.Author));
        Assert.Equal(Canonical(viaRest), Canonical(viaMcp));
        Assert.Equal(Canonical(viaRest), Canonical(viaCli));
    }

    private static string Canonical(List<TaskCommentDto> comments) => JsonSerializer.Serialize(comments, TeamJson.Options);

    private static Task<McpClient> ConnectMcpAsync(E2EHarness h, string pid) =>
        McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri($"{h.ServerUrl}{Routes.Fill(Routes.Mcp, ("projectId", pid))}"),
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + h.Token(pid, "dev-1") },
            TransportMode = HttpTransportMode.StreamableHttp,
        }));

    private static async Task<string> CallAsync(McpClient mcp, string tool, object args)
    {
        var res = await mcp.CallToolAsync(tool,
            JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(args, TeamJson.Options), TeamJson.Options)!);
        var text = string.Concat(res.Content.OfType<TextContentBlock>().Select(t => t.Text));
        Assert.True(res.IsError != true, $"{tool}: {text}");
        return text;
    }
}
