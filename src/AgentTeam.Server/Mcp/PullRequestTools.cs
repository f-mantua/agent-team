using System.ComponentModel;
using AgentTeam.Contracts;
using AgentTeam.Core;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentTeam.Server.Mcp;

/// <summary>MCP tools for pull requests on tasks (specs/011-task-pull-requests/contracts/pull-requests.md), on core.PullRequests.</summary>
[McpServerToolType]
public sealed class PullRequestTools(TeamCore core, McpSessions sessions)
{
    private const string UrlDescription = "Address of the pull request, e.g. 'https://github.com/owner/repo/pull/12'.";
    private const string TasksDescription = "1 to 50 tasks: 'T-n' numbers or ids.";

    [McpServerTool(Name = McpToolNames.LinkPullRequest, Idempotent = true)]
    [Description("Link a pull request to the tasks it delivers, as soon as you know its address, so the human sees what " +
        "waits for a merge. All the tasks or none; it changes no status and sends no message.")]
    public Task<CallToolResult> LinkPullRequest(
        McpServer server,
        [Description(UrlDescription)] string url,
        [Description(TasksDescription)] string[] tasks,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () => await core.PullRequests.LinkAsync(
            await sessions.For(core, server).RequireAgentAsync(cancellationToken), Request(url, tasks), cancellationToken));

    [McpServerTool(Name = McpToolNames.UnlinkPullRequest, Idempotent = true)]
    [Description("Remove a pull request from tasks, e.g. when it was linked by mistake. Returns the pull request with the tasks it still has.")]
    public Task<CallToolResult> UnlinkPullRequest(
        McpServer server,
        [Description(UrlDescription)] string url,
        [Description(TasksDescription)] string[] tasks,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () => await core.PullRequests.UnlinkAsync(
            await sessions.For(core, server).RequireAgentAsync(cancellationToken), Request(url, tasks), cancellationToken));

    [McpServerTool(Name = McpToolNames.ListPullRequests, ReadOnly = true)]
    [Description("List the project's linked pull requests with their state, their tasks and what each task waits for (mergeStatus). " +
        "'check' says whether the states are up to date.")]
    public Task<CallToolResult> ListPullRequests(McpServer server, CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
            await core.PullRequests.ListAsync(await sessions.For(core, server).RequireAgentAsync(cancellationToken), cancellationToken));

    private static PullRequestLinkRequest Request(string url, string[] tasks) => new() { Url = url, Tasks = tasks };
}
