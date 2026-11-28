# MCP tools v1

Endpoint: `http://127.0.0.1:5199/mcp/{projectId}` (Streamable HTTP, sessioni stateful). Il
progetto è fissato dall'URL. Dopo `join` la sessione MCP è legata all'agente: gli altri tool non
richiedono identità. Ogni tool chiama lo stesso servizio del Core dell'endpoint REST indicato
(SC-006). Errori: `isError: true` + JSON di `errors.md`. Output: JSON (stessi DTO della REST).

| Tool | Parametri | Equivalente REST | Descrizione per l'agente (sintesi) |
|---|---|---|---|
| `join` | `name`, `role`, `cliKind`, `team?` | `agents/join` | Unisciti al team. Chiamalo per primo; richiamalo se ricevi `not_joined`. |
| `whoami` | — | `agents/me` | Chi sei, il tuo team e il progetto. |
| `list_members` | `team?` | `GET agents` | Membri del team con ruolo e stato. |
| `set_status` | `status` | `PUT agents/me/status` | `idle` o `busy`. |
| `send_message` | `to[]`, `type`, `body`, `thread?`, `replyTo?`, `priority?`, `refs?`, `idempotencyKey?` | `POST messages` | Invia un messaggio. Per un handoff indica branch/commit e se sono pushati. Puoi scrivere al tuo team (`@<tuo-team>`); `@all` e altri team solo se sei `lead`, altrimenti scrivi al lead o a `human`. |
| `read_inbox` | `unackedOnly?`, `limit?`, `ack?` | `GET inbox` | Messaggi non confermati, direttive per prime; `ack=true` li conferma anche. |
| `ack_messages` | `ids[]` | `POST messages/ack` | Conferma i messaggi gestiti. |
| `wait_for_messages` | `timeoutSeconds?` (1–60, default 50) | `GET inbox/wait` | Attende messaggi nuovi (mai consegnati): quelli già letti e non confermati non lo risvegliano. Blocca la sessione: preferisci `team wait` in background. |
| `get_thread` | `thread` | `GET threads/{thread}` | Storia di una conversazione. |
| `ask` | `to`, `body`, `thread?`, `timeoutSeconds?` (≤ 60) | `POST questions` | Domanda e attendi risposta. |
| `answer` | `questionId`, `body` | `POST messages` (type `answer`, `replyTo`) | Rispondi a una domanda. |
| `list_tasks` | `status?`, `assignee?`, `mine?` | `GET tasks` | Task della board del progetto. |
| `get_task` | `id` | `GET tasks/{id}` | Dettaglio e storico. |
| `create_task` | `title`, `description?`, `assignee?`, `team?`, `dependsOn?`, `refs?` | `POST tasks` | Crea un task (tipicamente il lead). |
| `claim_task` | `id` | `POST tasks/{id}/claim` | Prendi un task libero. |
| `assign_task` | `id`, `assignee` | `POST tasks/{id}/assign` | Assegna un task. |
| `update_task_status` | `id`, `status`, `reason?` | `POST tasks/{id}/status` | Aggiorna lo stato; `blocked` richiede motivo. |
| `publish_contract` | `name`, `content`, `summary?`, `description?` | `POST contracts/{name}/versions` | Pubblica una nuova versione di un'interfaccia. |
| `get_contract` | `name`, `version?` | `GET contracts/{name}` | Leggi un contratto. |
| `list_contracts` | — | `GET contracts` | |
| `subscribe_contract` | `name` | `POST contracts/{name}/subscribe` | Ricevi un messaggio a ogni nuova versione. |
| `reserve_files` | `patterns[]`, `reason?`, `ttlMinutes?` | `POST reservations` | Dichiara i file che stai modificando. |
| `release_files` | `reservationId` | `DELETE reservations/{id}` | |
| `list_reservations` | — | `GET reservations` | |

Le *server instructions* MCP (inviate all'inizializzazione) riassumono le regole di `TEAM.md`:
join → lavora → `send_message` a fine passo → `read_inbox` tra un passo e l'altro → direttive
prima di tutto → mai chiudere il turno senza `team --as <nome> wait` in background → se l'umano ti parla direttamente rispondi, poi riprendi il ruolo.
