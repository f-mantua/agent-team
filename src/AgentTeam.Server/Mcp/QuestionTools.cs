using System.ComponentModel;
using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Core.Domain;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentTeam.Server.Mcp;

/// <summary>Tool MCP di domanda e risposta (contracts/mcp-tools.md), su core.Questions.</summary>
[McpServerToolType]
public sealed class QuestionTools(TeamCore core, McpSessions sessions)
{
    public const int MaxAskSeconds = 60;

    [McpServerTool(Name = McpToolNames.Ask)]
    [Description("Fai una domanda a un agente (o a 'human', 'lead@team') e attendi la risposta, al massimo 60 secondi. " +
        "Restituisce {question, answer}; answer è null se nessuno risponde in tempo: la domanda resta inviata e la " +
        "risposta arriverà nella tua inbox. Blocca la sessione durante l'attesa: per domande non urgenti usa send_message " +
        "con type 'question'.")]
    public Task<CallToolResult> Ask(
        McpServer server,
        [Description("Destinatario della domanda, es. 'tester', 'lead@backend', 'human'.")] string to,
        [Description("Testo della domanda: chiara e con il contesto necessario per rispondere.")] string body,
        [Description("Thread della conversazione (opzionale).")] string? thread = null,
        [Description("Secondi di attesa della risposta, da 1 a 60 (default 60).")] int timeoutSeconds = MaxAskSeconds,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
        {
            var caller = await sessions.For(core, server).RequireAgentAsync(cancellationToken);
            if (timeoutSeconds is < 1 or > MaxAskSeconds)
            {
                throw TeamException.Validation($"timeoutSeconds deve essere tra 1 e {MaxAskSeconds}.", ("field", "timeoutSeconds"));
            }
            return await core.Questions.AskAsync(caller,
                new AskRequest { To = to, Body = body, Thread = thread, TimeoutSeconds = timeoutSeconds }, cancellationToken);
        });

    [McpServerTool(Name = McpToolNames.Answer)]
    [Description("Rispondi a una domanda ricevuta (messaggio di tipo 'question'): la risposta va a chi l'ha posta, " +
        "nello stesso thread. Poi conferma la domanda con ack_messages.")]
    public Task<CallToolResult> Answer(
        McpServer server,
        [Description("Id del messaggio 'question' a cui rispondi.")] string questionId,
        [Description("Testo della risposta.")] string body,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
            await core.Questions.AnswerAsync(await sessions.For(core, server).RequireAgentAsync(cancellationToken), questionId, body, cancellationToken));
}
