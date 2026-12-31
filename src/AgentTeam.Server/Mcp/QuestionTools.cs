using System.ComponentModel;
using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Core.Domain;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentTeam.Server.Mcp;

/// <summary>MCP question-and-answer tools (contracts/mcp-tools.md), on core.Questions.</summary>
[McpServerToolType]
public sealed class QuestionTools(TeamCore core, McpSessions sessions)
{
    public const int MaxAskSeconds = 60;

    [McpServerTool(Name = McpToolNames.Ask)]
    [Description("Ask an agent (or 'human', 'lead@team') a question and wait for the answer, for at most 60 seconds. " +
        "Returns {question, answer}; answer is null if nobody answers in time: the question stays sent and the " +
        "answer will arrive in your inbox. Blocks the session while waiting: for non-urgent questions use send_message " +
        "with type 'question'.")]
    public Task<CallToolResult> Ask(
        McpServer server,
        [Description("Recipient of the question, e.g. 'tester', 'lead@backend', 'human'.")] string to,
        [Description("Question text: clear, with the context needed to answer.")] string body,
        [Description("Conversation thread (optional).")] string? thread = null,
        [Description("Seconds to wait for the answer, 1 to 60 (default 60).")] int timeoutSeconds = MaxAskSeconds,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
        {
            var call = sessions.For(core, server);
            var caller = await call.RequireAgentAsync(cancellationToken);
            if (timeoutSeconds is < 1 or > MaxAskSeconds)
            {
                throw TeamException.Validation($"timeoutSeconds must be between 1 and {MaxAskSeconds}.", ("field", "timeoutSeconds"));
            }
            return await core.Sessions.DuringAsync(caller.ProjectId, call.Token!, false, cancellationToken,
                active => core.Questions.AskAsync(caller,
                new AskRequest { To = to, Body = body, Thread = thread, TimeoutSeconds = timeoutSeconds }, active));
        });

    [McpServerTool(Name = McpToolNames.Answer)]
    [Description("Answer a question you received (a message of type 'question'): the answer goes to whoever asked it, " +
        "in the same thread. Then acknowledge the question with ack_messages. Refused with already_answered when the human " +
        "has already answered in your place: the error has that answer; follow it and do not answer again.")]
    public Task<CallToolResult> Answer(
        McpServer server,
        [Description("Id of the 'question' message you are answering.")] string questionId,
        [Description("Answer text.")] string body,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
            await core.Questions.AnswerAsync(await sessions.For(core, server).RequireAgentAsync(cancellationToken), questionId, body, ct: cancellationToken));
}
