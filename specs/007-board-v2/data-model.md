# Data model: Board v2 (007)

Storage migration `0004_board_v2.sql` (SQLite). Protocol 1.2 additive fields.

## Message (changed)

| Field | Type | Rule |
|---|---|---|
| `expiresAt` | timestamp, optional | Only on `question`; set by `team permit` = sent + `permissionTimeoutMinutes`. Must be after `createdAt`. Ignored on other types (refused with `validation_error` if given on them). Column `messages.expires_at`. |

Index `ix_messages_reply_to (project_id, reply_to)` for the open-question query.

## OpenQuestion (computed, not stored)

| Field | Source |
|---|---|
| `question` | the `question` MessageDto (recipients include `human`) |
| `asker` | `question.from` |
| `kind` | `permission` when thread starts with `perm-`, else `question` |
| `expiresAt` | `question.expiresAt` (may be null) |
| `state` | `open` / `answered` (answer from `human` with replyTo) / `expired` (expiry notice with replyTo, or `expiresAt` passed) |

Only `open` ones are listed. Transition `open → answered | expired` is final.

## Token (changed: `agent_tokens.kind`)

| Field | Type | Rule |
|---|---|---|
| `kind` | `session` \| `board` \| `answer` | `answer`: agent always `human`. |
| `expires_at` | timestamp, nullable | Required for `answer` (1–168 h after creation, default 8 h); null for others. |

Revoking board access (`DELETE board/access`) deletes `board` and `answer` tokens of the project.
An expired `answer` token is refused (`unauthorized`, reason `expired`) and deleted.

## RunnerLogLine (new table `runner_log_lines`)

| Field | Type | Rule |
|---|---|---|
| `project_id`, `agent` | text | agent must exist in the project |
| `seq` | integer | server-assigned, increasing per agent |
| `at` | timestamp | from the runner entry |
| `turn` | integer, nullable | runner turn number |
| `kind` | `cli` \| `runner` \| `gap` | `gap` = lines dropped by the runner; text says how many |
| `text` | text | readable line (as `team logs`), max 4000 chars (cut with ` …[cut]`) |

At most 2000 rows per agent (oldest deleted in the same transaction). Deleted with the agent.

## RunnerTurn (new table `runner_turns`)

| Field | Type | Rule |
|---|---|---|
| `project_id`, `agent`, `turn` | | key; turn = runner turn number (restarts reset it: key also has `runner_started_at`) |
| `runner_started_at` | timestamp | distinguishes runner lives |
| `started_at`, `ended_at` | timestamp | `ended_at` null while running |
| `outcome` | text, nullable | runner `TurnOutcome` text |
| `exit_code` | int, nullable | |
| `cost_usd` | decimal, nullable | when the CLI reports it |

Last 50 per agent kept.

## View address (web only)

`/board/{pid}` · `/board/{pid}/kanban` · `/board/{pid}/questions` · `/board/{pid}/agents` ·
`/board/{pid}/agents/{name}` · `/board/{pid}/feed`. No tokens; tokens live in `sessionStorage`
(`agent-team.board-token.<pid>`, new `agent-team.answer-token.<pid>`).
