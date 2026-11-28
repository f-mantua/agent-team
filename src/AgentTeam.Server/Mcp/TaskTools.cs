using System.ComponentModel;
using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Core.Domain;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentTeam.Server.Mcp;

/// <summary>Tool MCP della board dei task (contracts/mcp-tools.md), su core.Tasks.</summary>
[McpServerToolType]
public sealed class TaskTools(TeamCore core, McpSessions sessions)
{
    private const string IdDescription = "Task: numero leggibile (es. 'T-3') o id ULID.";
    private const string StatusValues = "todo, doing, review, done, blocked";

    [McpServerTool(Name = McpToolNames.ListTasks, ReadOnly = true)]
    [Description("Elenca i task della board del progetto. Usalo per vedere cosa c'è da fare (status 'todo'), " +
        "cosa stai facendo (mine=true) o cosa è in review.")]
    public Task<CallToolResult> ListTasks(
        McpServer server,
        [Description("Filtra per stato: " + StatusValues + ".")] string? status = null,
        [Description("Filtra per assegnatario (nome dell'agente).")] string? assignee = null,
        [Description("Solo i task assegnati a te.")] bool mine = false,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
        {
            var caller = await sessions.For(core, server).RequireAgentAsync(cancellationToken);
            return await core.Tasks.ListAsync(caller, ParseStatus(status), assignee, null, mine, cancellationToken);
        });

    [McpServerTool(Name = McpToolNames.GetTask, ReadOnly = true)]
    [Description("Dettaglio di un task con lo storico dei cambi di stato. Leggilo prima di iniziare a lavorarci.")]
    public Task<CallToolResult> GetTask(
        McpServer server,
        [Description(IdDescription)] string id,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
            await core.Tasks.GetAsync(await sessions.For(core, server).RequireAgentAsync(cancellationToken), id, cancellationToken));

    [McpServerTool(Name = McpToolNames.CreateTask)]
    [Description("Crea un task sulla board (tipicamente lo fa il lead per suddividere il lavoro). Se indichi " +
        "un assegnatario, riceve un messaggio. Restituisce il task con il suo numero (es. 'T-4').")]
    public Task<CallToolResult> CreateTask(
        McpServer server,
        [Description("Titolo breve (1-200 caratteri).")] string title,
        [Description("Descrizione: obiettivo, criteri di accettazione, vincoli.")] string? description = null,
        [Description("Agente a cui assegnarlo (opzionale).")] string? assignee = null,
        [Description("Team responsabile (opzionale).")] string? team = null,
        [Description("Task da cui dipende (numeri 'T-n' o id).")] string[]? dependsOn = null,
        [Description("Riferimenti: [{kind: file|branch|commit|pr|url|task|contract, value, pushed?, note?}].")] RefDto[]? refs = null,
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
    [Description("Prendi in carico un task libero: diventi l'assegnatario e passa a 'doing'. Se un altro agente " +
        "l'ha già preso ricevi 'task_already_claimed': scegline un altro.")]
    public Task<CallToolResult> ClaimTask(
        McpServer server,
        [Description(IdDescription)] string id,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
            await core.Tasks.ClaimAsync(await sessions.For(core, server).RequireAgentAsync(cancellationToken), id, null, cancellationToken));

    [McpServerTool(Name = McpToolNames.AssignTask)]
    [Description("Assegna un task a un agente (tipicamente il lead); l'assegnatario riceve un messaggio.")]
    public Task<CallToolResult> AssignTask(
        McpServer server,
        [Description(IdDescription)] string id,
        [Description("Nome dell'agente a cui assegnarlo.")] string assignee,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
            await core.Tasks.AssignAsync(await sessions.For(core, server).RequireAgentAsync(cancellationToken), id, assignee, cancellationToken));

    [McpServerTool(Name = McpToolNames.UpdateTaskStatus)]
    [Description("Aggiorna lo stato di un task: todo → doing → review → done. Metti 'review' quando hai finito " +
        "e fatto push (il lead viene avvisato); 'blocked' richiede il motivo (reason). Transizioni non ammesse → " +
        "'invalid_transition'.")]
    public Task<CallToolResult> UpdateTaskStatus(
        McpServer server,
        [Description(IdDescription)] string id,
        [Description("Nuovo stato: " + StatusValues + ".")] string status,
        [Description("Motivo (obbligatorio per 'blocked').")] string? reason = null,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
        {
            var caller = await sessions.For(core, server).RequireAgentAsync(cancellationToken);
            var to = ParseStatus(status) ?? throw InvalidStatus(status);
            return await core.Tasks.UpdateStatusAsync(caller, id, new UpdateTaskStatusRequest { Status = to, Reason = reason }, cancellationToken);
        });

    private static TaskState? ParseStatus(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null
        : Enum.TryParse<TaskState>(value.Trim(), ignoreCase: true, out var s) && Enum.IsDefined(s) && !char.IsDigit(value.Trim()[0]) ? s
        : throw InvalidStatus(value);

    private static TeamException InvalidStatus(string? value) =>
        TeamException.Validation($"Stato non valido: '{value}'. Usa {StatusValues}.", ("field", "status"));
}
