# Data Model: Team Messaging v1

Database unico per istanza (`~/.agent-team/team.db`). **Ogni tabella di dominio ha `project_id`
(NOT NULL, FK) e ogni chiave univoca di dominio include `project_id`** (FR-034). ID = ULID stringa
(26 char). Date = testo ISO-8601 UTC. JSON = testo.

## Entità

### Project — `projects`
| Campo | Tipo | Regole |
|---|---|---|
| id | ULID | PK, generato da `init`, immutabile |
| name | text | unico per istanza (case-insensitive), `^[a-z0-9][a-z0-9-]{1,62}$` |
| root_path | text | cartella di origine (informativa) |
| board_provider | text | `local` (v1); `github` riservato a v2 |
| board_settings | json | impostazioni del provider (vuoto per `local`) |
| created_at | date | |

### Team — `teams`
| Campo | Tipo | Regole |
|---|---|---|
| project_id, name | | PK composta; `name` come sopra |
| lead_agent | text? | nome di un agente del team con ruolo `lead` |
| created_at | date | |

Il team `default` viene creato da `init`. Il team speciale per l'umano non esiste: `human` è membro
implicito di ogni team (FR-004).

### Agent — `agents`
| Campo | Tipo | Regole |
|---|---|---|
| project_id, name | | PK; `name` unico nel progetto (non solo nel team) |
| team | text | FK → teams |
| role | text | `lead` \| `dev` \| `tester` \| `reviewer` \| `human` \| custom `^[a-z][a-z0-9-]{0,31}$` |
| cli_kind | text | `copilot` \| `claude` \| `codex` \| `human` \| `other` |
| status | text | `idle` \| `busy` \| `waiting` \| `offline` (derivato, vedi sotto) |
| token_hash | text | SHA-256 del token di sessione |
| last_seen_at | date | aggiornato a ogni chiamata autenticata |
| joined_at | date | |

Stato: `waiting` mentre ha un long-poll aperto; `busy` se impostato esplicitamente
(`team status busy`) o dopo una presa in carico task; `offline` se `now - last_seen_at > 10 min` e
nessun wait aperto (calcolato in lettura, non salvato); altrimenti `idle`.

Nota: il nome è unico nel progetto (non solo nel team) così che `tester` sia sempre risolvibile
senza ambiguità; l'indirizzo completo resta `nome@team`.

### Message — `messages` (immutabile, append-only)
| Campo | Tipo | Regole |
|---|---|---|
| id | ULID | PK |
| project_id | ULID | |
| protocol_version | text | `"1.0"` |
| from_agent | text | mittente (agente o `human`) |
| to_raw | json | indirizzi così come scritti (`["tester", "@frontend"]`) |
| type | text | `task` `status` `handoff` `bug` `question` `answer` `contract` `directive` `ack` `info` |
| thread | text | default = id del messaggio; `^[A-Za-z0-9._-]{1,80}$` |
| reply_to | ULID? | messaggio dello stesso progetto |
| priority | text | `low` \| `normal` \| `high` \| `urgent`; `directive` è sempre trattato come sopra `urgent` |
| body | text | ≤ 64 KB UTF-8 |
| refs | json | lista di Ref (vedi sotto) |
| idempotency_key | text? | unico per (project_id, from_agent, idempotency_key) |
| created_at | date | |

**Ref**: `{ "kind": "file"|"branch"|"commit"|"pr"|"url"|"task"|"contract", "value": "...",
"pushed": bool? , "note": "..."? }` (FR-040).

### Receipt — `receipts` (una per destinatario risolto)
| Campo | Tipo | Regole |
|---|---|---|
| project_id, message_id, agent | | PK |
| delivered_at | date? | prima volta restituito da inbox/wait |
| acked_at | date? | conferma esplicita |

Risoluzione destinatari all'invio (FR-007): `nome` → agente del progetto; `nome@team` → agente se
appartiene a quel team; `@team` → tutti i membri del team escluso il mittente; `lead@team` → lead
del team; `human` → umano; `@all` → tutti gli agenti del progetto escluso il mittente.
Destinatari duplicati collassati. Errore se un indirizzo non risolve.
Broadcast: `@<proprio team>` consentito a tutti; `@all` e `@<altro team>` solo a mittenti con
ruolo `human` o `lead`, altrimenti `broadcast_forbidden`. Nomi riservati per team e agenti: `all`, `human`, `lead`.

Ordine inbox (FR-011): `directive` prima; poi `urgent` > `high` > `normal` > `low`; poi `id`.

### Task — `tasks`
| Campo | Tipo | Regole |
|---|---|---|
| id | ULID | PK |
| project_id, number | | `number` progressivo per progetto (`T-12`), unico |
| title | text | 1–200 char |
| description | text | ≤ 64 KB |
| status | text | `todo` `doing` `review` `done` `blocked` |
| assignee | text? | agente |
| team | text? | team proprietario (per notificare il lead) |
| created_by | text | |
| refs | json | lista di Ref |
| external_id, external_url | text? | collegamento board esterna (FR-038) |
| version | int | concorrenza ottimistica, +1 a ogni modifica |
| created_at, updated_at | date | |

`task_dependencies(project_id, task_id, depends_on_id)` · `task_history(project_id, task_id,
at, actor, from_status, to_status, assignee, reason)`.

**Transizioni**:
```
todo ──claim/assign──► doing ──► review ──► done
  ▲                      │  ▲       │
  └──────unassign────────┘  └───────┘ (review rifiutata → doing)
qualsiasi (≠ done) ──► blocked (reason obbligatoria) ──► stato precedente
done ──reopen──► todo
```
- `claim` su task libero in `todo`: atomico (`UPDATE ... WHERE assignee IS NULL AND version = ?`);
  il perdente riceve `task_already_claimed` (FR-019).
- Notifiche automatiche (FR-020): assegnazione → messaggio `task` all'assegnatario;
  `blocked`/`review` → messaggio `status` al lead del team (o a `human` se nessun lead).

### Contract — `contracts`, `contract_versions`, `contract_subscriptions`
- `contracts(project_id, name PK, owner, description, latest_version, created_at)`
- `contract_versions(project_id, name, version PK, content ≤ 256 KB, summary, published_by,
  published_at)` — immutabili.
- `contract_subscriptions(project_id, name, agent PK, subscribed_at)`
- Pubblicazione: version = latest + 1; messaggio `contract` a ogni iscritto con
  `refs=[{kind:"contract", value:"auth-lib@3"}]` e body con versione vecchia/nuova e `summary`.

### FileReservation — `file_reservations`
`(id ULID PK, project_id, agent, patterns json, reason, expires_at, released_at?, created_at)`.
Attiva se `released_at IS NULL AND expires_at > now`. Conflitto: vedi research R10.

### Event — `events` (append-only)
`(id ULID PK, project_id, at, actor, kind, subject_id, data json)`.
`kind`: `project.initialized`, `agent.joined`, `agent.left`, `message.sent`, `message.acked`,
`task.created`, `task.updated`, `contract.published`, `reservation.created`,
`reservation.released`, `reservation.conflict`.

### Istanza — `schema_migrations(version, applied_at)` (senza project_id)

## Regole trasversali

- Ogni metodo di repository riceve `ProjectId` come primo parametro; non esistono API di lettura
  cross-progetto eccetto `ListProjects`/`FindProjectByName`.
- Un token autentica (project_id, agent): una richiesta il cui token appartiene a un progetto
  diverso da quello indirizzato → `forbidden_project`.
- Tutte le scritture di un'operazione (messaggio + receipt + evento; task + history + messaggio)
  avvengono in un'unica transazione.
