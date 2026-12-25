using System.ComponentModel;
using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Core.Domain;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentTeam.Server.Mcp;

/// <summary>MCP messaging tools (contracts/mcp-tools.md); same Core services as REST.</summary>
[McpServerToolType]
public sealed class MessagingTools(TeamCore core, McpSessions sessions)
{
    public const int MaxWaitSeconds = 60;
    public const int DefaultWaitSeconds = 50;

    [McpServerTool(Name = McpToolNames.SendMessage)]
    [Description("Send a message to agents or teams. Use it at the end of every step to report the outcome " +
        "(status, handoff, bug, question, ...). For a 'handoff', commit first and put the branch and commit in refs " +
        "(pushed=true only if you pushed; push only if TEAM.md allows it, never on main). Only the human can send a " +
        "'directive'. Addresses: 'name', 'name@team', 'lead@team', " +
        "'human', '@team', '@all'. You can always write to your team ('@<your-team>'); '@all' and other teams only if " +
        "you are a 'lead'; otherwise write to your lead or to 'human'. Use thread to keep a conversation together.")]
    public Task<CallToolResult> SendMessage(
        McpServer server,
        [Description("Recipients, e.g. [\"tester\"], [\"lead@backend\"], [\"@frontend\"], [\"human\"].")] string[] to,
        [Description("Type: task, status, handoff, bug, question, answer, contract, directive, ack, info.")] MessageType type,
        [Description("Message text (64 KB max): what you did, what is needed, how to verify.")] string body,
        [Description("Conversation thread (e.g. 'login'); if omitted, the message starts a new thread.")] string? thread = null,
        [Description("Id of the message you are replying to (required for 'answer').")] string? replyTo = null,
        [Description("Priority: low, normal (default), high, urgent.")] Priority? priority = null,
        [Description("References: [{kind: file|branch|commit|pr|url|task|contract, value, pushed?, note?}].")] RefDto[]? refs = null,
        [Description("Key that makes resending the same message idempotent.")] string? idempotencyKey = null,
        [Description("For info only, deliver without waking managed recipients.")] bool? noWake = null,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
        {
            var caller = await sessions.For(core, server).RequireAgentAsync(cancellationToken);
            var request = new SendMessageRequest
            {
                To = to ?? [],
                Type = type,
                Body = body,
                Thread = thread,
                ReplyTo = replyTo,
                Priority = priority,
                Refs = refs,
                NoWake = noWake,
                IdempotencyKey = idempotencyKey,
            };
            return (await core.Messaging.SendAsync(caller, request, cancellationToken)).Message;
        });

    [McpServerTool(Name = McpToolNames.ReadInbox)]
    [Description("Read your inbox: the messages not yet acknowledged, with the human's 'directive' messages first " +
        "(they take priority over everything). Call it between steps. Reading does not acknowledge: after handling a " +
        "message call ack_messages, or pass ack=true to read and acknowledge in one go.")]
    public Task<CallToolResult> ReadInbox(
        McpServer server,
        [Description("Only unacknowledged messages (default true); false to also see acknowledged ones.")] bool unackedOnly = true,
        [Description("Maximum number of messages (default 50).")] int limit = 50,
        [Description("If true, also acknowledges the returned messages (they will not be shown to you again).")] bool ack = false,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
            await core.Messaging.InboxAsync(await sessions.For(core, server).RequireAgentAsync(cancellationToken), unackedOnly, limit, ack, cancellationToken));

    [McpServerTool(Name = McpToolNames.AckMessages, Idempotent = true)]
    [Description("Acknowledge (ack) the messages you have handled, so they no longer show up in your inbox. " +
        "Returns the ids actually acknowledged.")]
    public Task<CallToolResult> AckMessages(
        McpServer server,
        [Description("Ids of the messages to acknowledge.")] string[] ids,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
        {
            var caller = await sessions.For(core, server).RequireAgentAsync(cancellationToken);
            return new AckRequest(await core.Messaging.AckAsync(caller, ids ?? [], cancellationToken));
        });

    [McpServerTool(Name = McpToolNames.WaitForMessages, ReadOnly = true)]
    [Description("Wait for new messages (never delivered before): returns as soon as at least one arrives, or an empty " +
        "list when the timeout expires. It blocks the session for the whole wait and is limited to 60 seconds: to keep " +
        "listening between turns, instead start 'team --as <name> wait --until-message' (no timeout of its own) in the background " +
        "with your shell, as the last action of every turn; if it ends without messages and without an error printed by team, " +
        "start it again. Does not acknowledge messages.")]
    public Task<CallToolResult> WaitForMessages(
        McpServer server,
        [Description("Maximum seconds to wait, 1 to 60 (default 50).")] int timeoutSeconds = DefaultWaitSeconds,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
        {
            var call = sessions.For(core, server);
            var caller = await call.RequireAgentAsync(cancellationToken);
            if (timeoutSeconds is < 1 or > MaxWaitSeconds)
            {
                throw TeamException.Validation($"timeoutSeconds must be between 1 and {MaxWaitSeconds}.", ("field", "timeoutSeconds"));
            }
            return await core.Sessions.DuringAsync(caller.ProjectId, call.Token!, false, cancellationToken,
                active => core.Messaging.WaitAsync(caller, TimeSpan.FromSeconds(timeoutSeconds), active));
        });

    [McpServerTool(Name = McpToolNames.GetThread, ReadOnly = true)]
    [Description("Full history of a conversation (thread), in chronological order. Useful to recover the " +
        "context before replying. With replyTo, only the replies to that message.")]
    public Task<CallToolResult> GetThread(
        McpServer server,
        [Description("Thread name (e.g. 'login').")] string thread,
        [Description("Optional: id of a message; only the thread's replies to it are returned.")] string? replyTo = null,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
            await core.Messaging.GetThreadAsync(await sessions.For(core, server).RequireAgentAsync(cancellationToken), thread, cancellationToken, replyTo));
}
