using System.ComponentModel;
using AgentTeam.Contracts;
using AgentTeam.Core;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentTeam.Server.Mcp;

/// <summary>Tool MCP dei contratti di interfaccia versionati (contracts/mcp-tools.md), su core.Contracts.</summary>
[McpServerToolType]
public sealed class ContractTools(TeamCore core, McpSessions sessions)
{
    private const string NameDescription = "Nome del contratto (2-63 caratteri minuscoli, cifre o '-', es. 'login-api').";

    [McpServerTool(Name = McpToolNames.PublishContract)]
    [Description("Pubblica una nuova versione di un'interfaccia condivisa (API, schema, formato di file) prima che " +
        "altri ci lavorino sopra. La prima pubblicazione crea il contratto; ogni pubblicazione successiva incrementa " +
        "la versione e avvisa gli iscritti. Massimo 256 KB.")]
    public Task<CallToolResult> PublishContract(
        McpServer server,
        [Description(NameDescription)] string name,
        [Description("Contenuto completo della nuova versione (es. OpenAPI, firme, JSON schema).")] string content,
        [Description("Riassunto delle modifiche rispetto alla versione precedente.")] string? summary = null,
        [Description("Descrizione del contratto (usata alla creazione).")] string? description = null,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
        {
            var caller = await sessions.For(core, server).RequireAgentAsync(cancellationToken);
            return await core.Contracts.PublishAsync(caller, name,
                new PublishContractRequest { Content = content, Summary = summary, Description = description }, cancellationToken);
        });

    [McpServerTool(Name = McpToolNames.GetContract, ReadOnly = true)]
    [Description("Leggi un contratto: l'ultima versione o una versione specifica. Leggilo prima di implementare " +
        "o usare un'interfaccia di un altro agente.")]
    public Task<CallToolResult> GetContract(
        McpServer server,
        [Description(NameDescription)] string name,
        [Description("Versione da leggere (default: l'ultima).")] int? version = null,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
            await core.Contracts.GetAsync(await sessions.For(core, server).RequireAgentAsync(cancellationToken), name, version, cancellationToken));

    [McpServerTool(Name = McpToolNames.ListContracts, ReadOnly = true)]
    [Description("Elenca i contratti del progetto con proprietario, ultima versione e iscritti.")]
    public Task<CallToolResult> ListContracts(McpServer server, CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
            await core.Contracts.ListAsync(await sessions.For(core, server).RequireAgentAsync(cancellationToken), cancellationToken));

    [McpServerTool(Name = McpToolNames.SubscribeContract, Idempotent = true)]
    [Description("Iscriviti a un contratto che usi: a ogni nuova versione ricevi un messaggio di tipo 'contract'. " +
        "Restituisce il contratto con l'elenco degli iscritti.")]
    public Task<CallToolResult> SubscribeContract(
        McpServer server,
        [Description(NameDescription)] string name,
        CancellationToken cancellationToken = default) =>
        McpErrors.RunAsync(async () =>
        {
            var caller = await sessions.For(core, server).RequireAgentAsync(cancellationToken);
            await core.Contracts.SubscribeAsync(caller, name, cancellationToken);
            var all = await core.Contracts.ListAsync(caller, cancellationToken);
            return all.Single(c => string.Equals(c.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
        });
}
