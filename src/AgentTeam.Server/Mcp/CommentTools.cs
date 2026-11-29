using System.ComponentModel;
using AgentTeam.Contracts;
using AgentTeam.Core;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentTeam.Server.Mcp;

/// <summary>MCP tools for task comments (specs/002-web-board/contracts/mcp-tools.md), on core.Comments.</summary>
[McpServerToolType]
public sealed class CommentTools(TeamCore core, McpSessions sessions)
{
    private const string TaskDescription = "Task: human-readable number (e.g. 'T-3') or ULID id.";

    [McpServerTool(Name = McpToolNames.AddComment)]
    [Description("Comment on a task. The assignee, the team lead and earlier commenters receive it as a 'comment' " +
        "message in thread 'task-<T-n>'. Use it for remarks about a task instead of a loose message.")]
    public Task<CallToolResult> AddComment(
        McpServer server,
        [Description(TaskDescription)] string task,
        [Description("The comment text (up to 64 KB).")] string body,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
        {
            var caller = await sessions.For(core, server).RequireAgentAsync(cancellationToken);
            return await core.Comments.AddAsync(caller, task, new AddCommentRequest { Body = body }, cancellationToken);
        });

    [McpServerTool(Name = McpToolNames.ListComments, ReadOnly = true)]
    [Description("All comments on a task, oldest first, with author, time and recipients. Read them when you " +
        "receive a 'comment' message.")]
    public Task<CallToolResult> ListComments(
        McpServer server,
        [Description(TaskDescription)] string task,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
            await core.Comments.ListAsync(await sessions.For(core, server).RequireAgentAsync(cancellationToken), task, cancellationToken));
}
