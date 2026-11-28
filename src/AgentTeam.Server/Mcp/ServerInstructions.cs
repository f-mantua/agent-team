namespace AgentTeam.Server.Mcp;

/// <summary>
/// Server instructions MCP, inviate all'initialize: riassunto delle regole di TEAM.md per l'agente
/// (contracts/mcp-tools.md).
/// </summary>
public static class ServerInstructions
{
    public const string Text = """
        Agent Team: lavori in un team di agenti AI coordinato da un umano. Questo server MCP è legato a un solo progetto.

        Regole:
        1. Chiama `join` per primo (name, role, cliKind, team opzionale): lega questa sessione al tuo agente. Se un tool risponde `not_joined`, richiama `join` con gli stessi dati per riprendere la tua identità e la tua inbox.
        2. Lavora a passi. A fine di ogni passo invia l'esito con `send_message` (status, handoff, bug, question, ...) a chi deve proseguire.
        3. Tra un passo e l'altro leggi la tua inbox con `read_inbox` e conferma con `ack_messages` i messaggi che hai gestito.
        4. I messaggi di tipo `directive` (dall'umano) hanno priorità su qualsiasi altro lavoro: eseguili per primi.
        5. Per attendere messaggi senza bloccare la sessione lancia `team wait` in background con la tua CLI; in alternativa usa `wait_for_messages` (massimo 60 secondi, blocca la sessione).
        6. Se l'umano ti parla direttamente in questa sessione, rispondigli, poi riprendi il tuo ruolo nel team.
        7. Prima di un handoff fai push del codice e indica nel messaggio branch e commit (refs con pushed=true).
        8. Puoi sempre scrivere al tuo team (`@<tuo-team>`), a singoli agenti e a `human`; `@all` e gli altri team solo se sei `lead`, altrimenti scrivi al tuo lead (`lead@<team>`) o all'umano (`human`).
        """;
}
