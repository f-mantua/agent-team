using System.ComponentModel;
using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Core.Domain;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentTeam.Server.Mcp;

/// <summary>Tool MCP di messaggistica (contracts/mcp-tools.md); stessi servizi del Core della REST.</summary>
[McpServerToolType]
public sealed class MessagingTools(TeamCore core, McpSessions sessions)
{
    public const int MaxWaitSeconds = 60;
    public const int DefaultWaitSeconds = 50;

    [McpServerTool(Name = McpToolNames.SendMessage)]
    [Description("Invia un messaggio ad agenti o team. Usalo a fine di ogni passo per comunicare l'esito " +
        "(status, handoff, bug, question, ...). Per un 'handoff' fai prima push e indica in refs branch e commit " +
        "con pushed=true, così chi riceve può lavorare sul tuo codice. Indirizzi: 'nome', 'nome@team', 'lead@team', " +
        "'human', '@team', '@all'. Puoi sempre scrivere al tuo team ('@<tuo-team>'); '@all' e gli altri team solo se " +
        "sei 'lead', altrimenti scrivi al tuo lead o a 'human'. Usa thread per tenere insieme una conversazione.")]
    public Task<CallToolResult> SendMessage(
        McpServer server,
        [Description("Destinatari, es. [\"tester\"], [\"lead@backend\"], [\"@frontend\"], [\"human\"].")] string[] to,
        [Description("Tipo: task, status, handoff, bug, question, answer, contract, directive, ack, info.")] MessageType type,
        [Description("Testo del messaggio (massimo 64 KB): cosa hai fatto, cosa serve, come verificare.")] string body,
        [Description("Thread della conversazione (es. 'login'); se omesso il messaggio apre un nuovo thread.")] string? thread = null,
        [Description("Id del messaggio a cui rispondi (obbligatorio per 'answer').")] string? replyTo = null,
        [Description("Priorità: low, normal (default), high, urgent.")] Priority? priority = null,
        [Description("Riferimenti: [{kind: file|branch|commit|pr|url|task|contract, value, pushed?, note?}].")] RefDto[]? refs = null,
        [Description("Chiave per rendere idempotente un nuovo invio dello stesso messaggio.")] string? idempotencyKey = null,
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
                IdempotencyKey = idempotencyKey,
            };
            return (await core.Messaging.SendAsync(caller, request, cancellationToken)).Message;
        });

    [McpServerTool(Name = McpToolNames.ReadInbox)]
    [Description("Leggi la tua inbox: i messaggi non ancora confermati, con i 'directive' dell'umano per primi " +
        "(hanno priorità su tutto). Chiamalo tra un passo e l'altro. Leggere non conferma: dopo aver gestito un " +
        "messaggio chiama ack_messages, oppure passa ack=true per leggere e confermare in un colpo solo.")]
    public Task<CallToolResult> ReadInbox(
        McpServer server,
        [Description("Solo i non confermati (default true); false per vedere anche i già confermati.")] bool unackedOnly = true,
        [Description("Numero massimo di messaggi (default 50).")] int limit = 50,
        [Description("Se true conferma anche i messaggi restituiti (non ti verranno più riproposti).")] bool ack = false,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
            await core.Messaging.InboxAsync(await sessions.For(core, server).RequireAgentAsync(cancellationToken), unackedOnly, limit, ack, cancellationToken));

    [McpServerTool(Name = McpToolNames.AckMessages, Idempotent = true)]
    [Description("Conferma (ack) i messaggi che hai gestito, così non tornano più nella tua inbox. " +
        "Restituisce gli id effettivamente confermati.")]
    public Task<CallToolResult> AckMessages(
        McpServer server,
        [Description("Id dei messaggi da confermare.")] string[] ids,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
        {
            var caller = await sessions.For(core, server).RequireAgentAsync(cancellationToken);
            return new AckRequest(await core.Messaging.AckAsync(caller, ids ?? [], cancellationToken));
        });

    [McpServerTool(Name = McpToolNames.WaitForMessages, ReadOnly = true)]
    [Description("Attendi nuovi messaggi (mai consegnati prima): ritorna appena ne arriva almeno uno, oppure una lista " +
        "vuota allo scadere del timeout. Blocca la sessione per tutta l'attesa ed è limitato a 60 secondi: per restare " +
        "in ascolto tra un turno e l'altro lancia invece 'team --as <nome> wait --timeout 600' in background con la tua " +
        "shell, come ultima azione di ogni turno. Non conferma i messaggi.")]
    public Task<CallToolResult> WaitForMessages(
        McpServer server,
        [Description("Secondi di attesa massima, da 1 a 60 (default 50).")] int timeoutSeconds = DefaultWaitSeconds,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
        {
            var caller = await sessions.For(core, server).RequireAgentAsync(cancellationToken);
            if (timeoutSeconds is < 1 or > MaxWaitSeconds)
            {
                throw TeamException.Validation($"timeoutSeconds deve essere tra 1 e {MaxWaitSeconds}.", ("field", "timeoutSeconds"));
            }
            return await core.Messaging.WaitAsync(caller, TimeSpan.FromSeconds(timeoutSeconds), cancellationToken);
        });

    [McpServerTool(Name = McpToolNames.GetThread, ReadOnly = true)]
    [Description("Storia completa di una conversazione (thread), in ordine cronologico. Utile per riprendere il " +
        "contesto prima di rispondere.")]
    public Task<CallToolResult> GetThread(
        McpServer server,
        [Description("Nome del thread (es. 'login').")] string thread,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
            await core.Messaging.GetThreadAsync(await sessions.For(core, server).RequireAgentAsync(cancellationToken), thread, cancellationToken));
}
