# Codici di errore (comuni a REST, MCP, CLI)

Formato: `{ "code": "...", "message": "testo leggibile con cosa correggere", "details": {...} }`.
REST: `application/problem+json` con campi standard + `code`. MCP: tool result `isError: true`,
contenuto testuale = lo stesso JSON. CLI: `error[<code>]: <message>` su stderr; con `--json` il
JSON su stdout.

| code | HTTP | CLI exit | Quando |
|---|---|---|---|
| `validation_error` | 400 | 2 | parametri non validi (details: campo → motivo) |
| `message_too_large` | 413 | 2 | body > 64 KB / contratto > 256 KB |
| `unauthorized` | 401 | 3 | token mancante o non valido |
| `forbidden_project` | 403 | 3 | token di un altro progetto |
| `broadcast_forbidden` | 403 | 3 | `@all` o `@<altro team>` usato da un ruolo diverso da `human`/`lead` |
| `reserved_name` | 400 | 2 | nome di team o agente riservato (`all`, `human`, `lead`) |
| `not_joined` | 401 | 3 | sessione MCP non legata a un agente: chiamare `join` |
| `project_not_found` | 404 | 4 | progetto inesistente / nessun `.team/config.json` trovato |
| `recipient_not_found` | 404 | 4 | un indirizzo non risolve (details: indirizzi) |
| `team_not_found` | 404 | 4 | |
| `agent_not_found` | 404 | 4 | |
| `task_not_found` | 404 | 4 | |
| `contract_not_found` | 404 | 4 | anche versione inesistente |
| `project_name_conflict` | 409 | 5 | nome progetto già in uso (details: `suggestion`) |
| `agent_name_conflict` | 409 | 5 | nome agente già usato da un altro ruolo/team nel progetto |
| `task_already_claimed` | 409 | 5 | presa in carico persa (details: `assignee`) |
| `invalid_transition` | 409 | 5 | transizione di stato task non ammessa |
| `version_conflict` | 409 | 5 | concorrenza ottimistica su task |
| `reservation_conflict` | 409 | 5 | details: `[{agent, patterns, expiresAt}]` |
| `wait_timeout` | 204 | 10 | nessun messaggio entro il timeout (non è un errore) |
| `server_unreachable` | — | 20 | solo CLI: server non raggiungibile; suggerisce `team serve` |
| `internal_error` | 500 | 1 | |

Exit code 0 = successo. `wait_timeout` usa un exit code dedicato (10) così che uno script o un
agente distinguano "nessun messaggio" da un errore.
