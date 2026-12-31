using System.ComponentModel;
using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Core.Domain;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentTeam.Server.Mcp;

/// <summary>MCP tools for the task board (contracts/mcp-tools.md), on core.Tasks.</summary>
[McpServerToolType]
public sealed class TaskTools(TeamCore core, McpSessions sessions)
{
    private const string IdDescription = "Task: human-readable number (e.g. 'T-3') or ULID id.";
    private const string StatusValues = "todo, doing, review, done, blocked";

    [McpServerTool(Name = McpToolNames.ListTasks, ReadOnly = true)]
    [Description("List the tasks on the project's board. Use it to see what needs doing (status 'todo'), " +
        "what you are doing (mine=true) or what is in review.")]
    public Task<CallToolResult> ListTasks(
        McpServer server,
        [Description("Filter by status: " + StatusValues + ".")] string? status = null,
        [Description("Filter by assignee (agent name).")] string? assignee = null,
        [Description("Only tasks assigned to you.")] bool mine = false,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
        {
            var caller = await sessions.For(core, server).RequireAgentAsync(cancellationToken);
            return await core.Tasks.ListAsync(caller, ParseStatus(status), assignee, null, mine, cancellationToken);
        });

    [McpServerTool(Name = McpToolNames.GetTask, ReadOnly = true)]
    [Description("Details of a task with its status-change history. Read it before you start working on it.")]
    public Task<CallToolResult> GetTask(
        McpServer server,
        [Description(IdDescription)] string id,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
            await core.Tasks.GetAsync(await sessions.For(core, server).RequireAgentAsync(cancellationToken), id, cancellationToken));

    [McpServerTool(Name = McpToolNames.CreateTask)]
    [Description("Create a task on the board (typically done by the lead to split up the work). If you give " +
        "an assignee, they receive a message. Returns the task with its number (e.g. 'T-4').")]
    public Task<CallToolResult> CreateTask(
        McpServer server,
        [Description("Short title (1-200 characters).")] string title,
        [Description("Description: goal, acceptance criteria, constraints.")] string? description = null,
        [Description("Agent to assign it to (optional).")] string? assignee = null,
        [Description("Responsible team (optional).")] string? team = null,
        [Description("Tasks it depends on ('T-n' numbers or ids).")] string[]? dependsOn = null,
        [Description("References: [{kind: file|branch|commit|pr|url|task|contract, value, pushed?, note?}].")] RefDto[]? refs = null,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
        {
            var caller = await sessions.For(core, server).RequireAgentAsync(cancellationToken);
            return await core.Tasks.CreateAsync(caller, new CreateTaskRequest
            {
                Title = title,
                Description = description,
                Assignee = assignee,
                Team = team,
                DependsOn = dependsOn,
                Refs = refs,
            }, cancellationToken);
        });

    [McpServerTool(Name = McpToolNames.ClaimTask)]
    [Description("Claim an unassigned task: you become the assignee and it moves to 'doing'. If another agent " +
        "already took it, you get 'task_already_claimed': pick another one.")]
    public Task<CallToolResult> ClaimTask(
        McpServer server,
        [Description(IdDescription)] string id,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
            await core.Tasks.ClaimAsync(await sessions.For(core, server).RequireAgentAsync(cancellationToken), id, null, cancellationToken));

    [McpServerTool(Name = McpToolNames.AssignTask)]
    [Description("Assign a task to an agent (typically done by the lead); the assignee receives a message.")]
    public Task<CallToolResult> AssignTask(
        McpServer server,
        [Description(IdDescription)] string id,
        [Description("Name of the agent to assign it to.")] string assignee,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
            await core.Tasks.AssignAsync(await sessions.For(core, server).RequireAgentAsync(cancellationToken), id, assignee, cancellationToken));

    [McpServerTool(Name = McpToolNames.UpdateTaskStatus)]
    [Description("Update a task's status: todo → doing → review → done. Set 'review' when you are done " +
        "and have pushed (the lead is notified); 'blocked' requires a reason (reason). Disallowed transitions → " +
        "'invalid_transition'.")]
    public Task<CallToolResult> UpdateTaskStatus(
        McpServer server,
        [Description(IdDescription)] string id,
        [Description("New status: " + StatusValues + ".")] string status,
        [Description("Reason (required for 'blocked').")] string? reason = null,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
        {
            var caller = await sessions.For(core, server).RequireAgentAsync(cancellationToken);
            var to = ParseStatus(status) ?? throw InvalidStatus(status);
            return await core.Tasks.UpdateStatusAsync(caller, id, new UpdateTaskStatusRequest { Status = to, Reason = reason }, cancellationToken);
        });

    [McpServerTool(Name = McpToolNames.ReleaseTasks, Idempotent = true)]
    [Description("Mark tasks in 'done' as Released: their work is on the main branch and nothing is left to do. All the tasks " +
        "or none; a task in another status gives 'invalid_transition'. It is a mark, not a status, and sends no message.")]
    public Task<CallToolResult> ReleaseTasks(
        McpServer server,
        [Description("1 to 50 tasks: 'T-n' numbers or ids.")] string[] tasks,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () => await core.Releases.ReleaseAsync(
            await sessions.For(core, server).RequireAgentAsync(cancellationToken), new ReleaseTasksRequest { Tasks = tasks }, cancellationToken));

    private static TaskState? ParseStatus(string? value) => EnumText.ParseOrNull<TaskState>(value, "status");

    private static TeamException InvalidStatus(string? value) =>
        TeamException.Validation($"Invalid status: '{value}'. Use {StatusValues}.", ("field", "status"));
}
