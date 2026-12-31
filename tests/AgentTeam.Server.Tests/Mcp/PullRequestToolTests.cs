using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests.Mcp;

/// <summary>link_pull_request, unlink_pull_request and list_pull_requests give the same results as REST.</summary>
public class PullRequestToolTests
{
    private const string Url = "https://github.com/o/r/pull/51";

    [Fact]
    public async Task Link_list_and_unlink_over_mcp()
    {
        await using var app = await TestApp.StartAsync();
        var (_, dev, tester) = await app.TwoAgentsAsync();
        await using var _ = dev;
        await using var __ = tester;
        foreach (var title in new[] { "Login", "Logout" })
        {
            (await dev.CallAsync(McpToolNames.CreateTask, new { title })).Ok<TaskDto>();
        }

        var linked = (await dev.CallAsync(McpToolNames.LinkPullRequest, new { url = Url, tasks = new[] { "T-1", "T-2" } })).Ok<LinkedPullRequestDto>();
        Assert.Equal(["T-1", "T-2"], linked.Tasks.Select(t => t.Number));
        var history = (await tester.CallAsync(McpToolNames.GetTask, new { id = "T-1" })).Ok<TaskDto>().History!;
        Assert.Equal(("dev-1", "linked PR " + Url), (history[^1].Actor, history[^1].Reason));

        var list = (await tester.CallAsync(McpToolNames.ListPullRequests)).Ok<PullRequestListDto>();
        Assert.Equal(linked.Id, Assert.Single(list.PullRequests).Id);
        Assert.False(list.Check.UpToDate);

        var left = (await tester.CallAsync(McpToolNames.UnlinkPullRequest, new { url = Url, tasks = new[] { "T-1" } })).Ok<LinkedPullRequestDto>();
        Assert.Equal(["T-2"], left.Tasks.Select(t => t.Number));
    }

    [Fact]
    public async Task Release_tasks_over_mcp()
    {
        await using var app = await TestApp.StartAsync();
        var (_, dev, tester) = await app.TwoAgentsAsync();
        await using var _ = dev;
        await using var __ = tester;
        (await dev.CallAsync(McpToolNames.CreateTask, new { title = "Login" })).Ok<TaskDto>();
        (await dev.CallAsync(McpToolNames.ReleaseTasks, new { tasks = new[] { "T-1" } })).Error(ErrorCodes.InvalidTransition);
        foreach (var status in new[] { "doing", "review", "done" })
        {
            (await dev.CallAsync(McpToolNames.UpdateTaskStatus, new { id = "T-1", status })).Ok<TaskDto>();
        }

        var released = (await tester.CallAsync(McpToolNames.ReleaseTasks, new { tasks = new[] { "T-1" } })).Ok<List<TaskDto>>();

        Assert.NotNull(Assert.Single(released).ReleasedAt);
    }

    [Fact]
    public async Task Errors_have_the_same_codes_as_rest()
    {
        await using var app = await TestApp.StartAsync();
        var (_, dev, tester) = await app.TwoAgentsAsync();
        await using var _ = dev;
        await using var __ = tester;

        foreach (var tool in new[] { McpToolNames.LinkPullRequest, McpToolNames.UnlinkPullRequest })
        {
            (await dev.CallAsync(tool, new { url = "file:///etc/passwd", tasks = new[] { "T-1" } })).Error(ErrorCodes.ValidationError);
            (await dev.CallAsync(tool, new { url = Url, tasks = Array.Empty<string>() })).Error(ErrorCodes.ValidationError);
        }
        (await dev.CallAsync(McpToolNames.LinkPullRequest, new { url = Url, tasks = new[] { "T-9" } })).Error(ErrorCodes.TaskNotFound);
    }

    [Fact]
    public async Task Tools_require_join()
    {
        await using var app = await TestApp.StartAsync();
        var pid = (await app.InitProjectAsync()).Project.Id;
        await using var client = await app.ConnectMcpAsync(pid);

        (await client.CallAsync(McpToolNames.ListPullRequests)).Error(ErrorCodes.NotJoined);
        (await client.CallAsync(McpToolNames.LinkPullRequest, new { url = Url, tasks = new[] { "T-1" } })).Error(ErrorCodes.NotJoined);
    }
}
