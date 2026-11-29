using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests.Mcp;

/// <summary>add_comment and list_comments (specs/002-web-board/contracts/mcp-tools.md).</summary>
public class CommentToolTests
{
    [Fact]
    public async Task Comment_reply_and_list_over_mcp()
    {
        await using var app = await TestApp.StartAsync();
        var (_, dev, tester) = await app.TwoAgentsAsync();
        await using var _ = dev;
        await using var __ = tester;
        var task = (await dev.CallAsync(McpToolNames.CreateTask, new { title = "Login", assignee = "dev-1" })).Ok<TaskDto>();

        var first = (await tester.CallAsync(McpToolNames.AddComment, new { task = "T-1", body = "empty ISBN?" })).Ok<TaskCommentDto>();
        Assert.Equal("T-1", first.TaskNumber);
        Assert.Equal("tester", first.Author);
        Assert.Equal(["dev-1@default"], first.Recipients);
        var inbox = (await dev.CallAsync(McpToolNames.ReadInbox)).Ok<List<MessageDto>>();
        var msg = Assert.Single(inbox, m => m.Type == MessageType.Comment);
        Assert.Equal("task-T-1", msg.Thread);
        Assert.Equal("[T-1 Login] empty ISBN?", msg.Body);

        var reply = (await dev.CallAsync(McpToolNames.AddComment, new { task = task.Id, body = "covered" })).Ok<TaskCommentDto>();
        Assert.Equal(["tester@default"], reply.Recipients);

        var list = (await tester.CallAsync(McpToolNames.ListComments, new { task = "T-1" })).Ok<List<TaskCommentDto>>();
        Assert.Equal(["empty ISBN?", "covered"], list.Select(c => c.Body));
        var byId = (await dev.CallAsync(McpToolNames.ListComments, new { task = task.Id })).Ok<List<TaskCommentDto>>();
        Assert.Equal(list.Select(c => c.Id), byId.Select(c => c.Id));
    }

    [Fact]
    public async Task Errors_have_the_same_codes_as_rest()
    {
        await using var app = await TestApp.StartAsync();
        var (_, dev, tester) = await app.TwoAgentsAsync();
        await using var _ = dev;
        await using var __ = tester;
        (await dev.CallAsync(McpToolNames.CreateTask, new { title = "Login" })).Ok<TaskDto>();

        (await dev.CallAsync(McpToolNames.AddComment, new { task = "T-9", body = "x" })).Error(ErrorCodes.TaskNotFound);
        (await dev.CallAsync(McpToolNames.ListComments, new { task = "T-9" })).Error(ErrorCodes.TaskNotFound);
        (await dev.CallAsync(McpToolNames.AddComment, new { task = "T-1", body = " " })).Error(ErrorCodes.ValidationError);
        (await dev.CallAsync(McpToolNames.AddComment, new { task = "T-1", body = new string('x', 64 * 1024 + 1) })).Error(ErrorCodes.MessageTooLarge);
        Assert.Empty((await dev.CallAsync(McpToolNames.ListComments, new { task = "T-1" })).Ok<List<TaskCommentDto>>());
    }

    [Fact]
    public async Task Tools_require_join()
    {
        await using var app = await TestApp.StartAsync();
        var pid = (await app.InitProjectAsync()).Project.Id;
        await using var client = await app.ConnectMcpAsync(pid);

        (await client.CallAsync(McpToolNames.ListComments, new { task = "T-1" })).Error(ErrorCodes.NotJoined);
    }
}
