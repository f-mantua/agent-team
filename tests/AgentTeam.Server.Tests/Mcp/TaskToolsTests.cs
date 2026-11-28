using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests.Mcp;

public class TaskToolsTests
{
    [Fact]
    public async Task Create_list_get_by_number_or_id()
    {
        await using var app = await TestApp.StartAsync();
        var (_, dev, tester) = await app.TwoAgentsAsync();
        await using var _ = dev;
        await using var __ = tester;

        var t1 = (await dev.CallAsync(McpToolNames.CreateTask, new
        {
            title = "Login", description = "Form di login", refs = new[] { new { kind = "file", value = "src/login.cs" } },
        })).Ok<TaskDto>();
        Assert.Equal("T-1", t1.Number);
        Assert.Equal(TaskState.Todo, t1.Status);
        Assert.Equal("src/login.cs", Assert.Single(t1.Refs).Value);
        var t2 = (await dev.CallAsync(McpToolNames.CreateTask, new { title = "Test login", assignee = "tester", dependsOn = new[] { "T-1" } })).Ok<TaskDto>();
        Assert.Equal("tester", t2.Assignee);
        Assert.Single(t2.DependsOn);

        Assert.Equal(2, (await dev.CallAsync(McpToolNames.ListTasks)).Ok<List<TaskDto>>().Count);
        Assert.Equal("T-2", Assert.Single((await tester.CallAsync(McpToolNames.ListTasks, new { mine = true })).Ok<List<TaskDto>>()).Number);
        Assert.Equal("T-2", Assert.Single((await dev.CallAsync(McpToolNames.ListTasks, new { assignee = "tester" })).Ok<List<TaskDto>>()).Number);
        Assert.Equal(2, (await dev.CallAsync(McpToolNames.ListTasks, new { status = "TODO" })).Ok<List<TaskDto>>().Count);
        Assert.Empty((await dev.CallAsync(McpToolNames.ListTasks, new { status = "done" })).Ok<List<TaskDto>>());
        (await dev.CallAsync(McpToolNames.ListTasks, new { status = "nope" })).Error(ErrorCodes.ValidationError);

        var byNumber = (await dev.CallAsync(McpToolNames.GetTask, new { id = "T-1" })).Ok<TaskDto>();
        Assert.NotNull(byNumber.History);
        Assert.Equal("Login", (await dev.CallAsync(McpToolNames.GetTask, new { id = t1.Id })).Ok<TaskDto>().Title);
        (await dev.CallAsync(McpToolNames.GetTask, new { id = "T-99" })).Error(ErrorCodes.TaskNotFound);
        (await dev.CallAsync(McpToolNames.CreateTask, new { title = "" })).Error(ErrorCodes.ValidationError);
    }

    [Fact]
    public async Task Claim_assign_and_update_status()
    {
        await using var app = await TestApp.StartAsync();
        var (_, dev, tester) = await app.TwoAgentsAsync();
        await using var _ = dev;
        await using var __ = tester;
        (await dev.CallAsync(McpToolNames.CreateTask, new { title = "Login" })).Ok<TaskDto>();

        var claimed = (await dev.CallAsync(McpToolNames.ClaimTask, new { id = "T-1" })).Ok<TaskDto>();
        Assert.Equal(TaskState.Doing, claimed.Status);
        Assert.Equal("dev-1", claimed.Assignee);
        var error = (await tester.CallAsync(McpToolNames.ClaimTask, new { id = "T-1" })).Error(ErrorCodes.TaskAlreadyClaimed);
        Assert.Equal("dev-1", error.Details!["assignee"]!.GetValue<string>());

        var review = (await dev.CallAsync(McpToolNames.UpdateTaskStatus, new { id = "T-1", status = "Review" })).Ok<TaskDto>();
        Assert.Equal(TaskState.Review, review.Status);
        (await dev.CallAsync(McpToolNames.UpdateTaskStatus, new { id = "T-1", status = "todo" })).Error(ErrorCodes.InvalidTransition);
        (await dev.CallAsync(McpToolNames.UpdateTaskStatus, new { id = "T-1", status = "blocked" })).Error(ErrorCodes.ValidationError);
        (await dev.CallAsync(McpToolNames.UpdateTaskStatus, new { id = "T-1", status = "chiuso" })).Error(ErrorCodes.ValidationError);
        var blocked = (await dev.CallAsync(McpToolNames.UpdateTaskStatus, new { id = "T-1", status = "blocked", reason = "manca API" })).Ok<TaskDto>();
        Assert.Equal(TaskState.Blocked, blocked.Status);

        var assigned = (await dev.CallAsync(McpToolNames.AssignTask, new { id = "T-1", assignee = "tester" })).Ok<TaskDto>();
        Assert.Equal("tester", assigned.Assignee);
        (await dev.CallAsync(McpToolNames.AssignTask, new { id = "T-1", assignee = "ghost" })).Error(ErrorCodes.AgentNotFound);
        (await dev.CallAsync(McpToolNames.ClaimTask, new { id = "T-42" })).Error(ErrorCodes.TaskNotFound);
    }
}
