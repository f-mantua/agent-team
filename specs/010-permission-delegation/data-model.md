# Data model: Permission delegation

## Permission

Table `permissions` (migration 0007), key `(project_id, id)`. Never deleted.

| Field | Meaning |
|---|---|
| `id` | ULID |
| `agent`, `team` | who asks (name and team at the time) |
| `tool`, `request` | tool name; the whole action on one line, as `team permit` writes it (1–8000 characters) |
| `category` | escalation category, when one matched |
| `routeReason` | why it took this route (1–300 characters, one line) |
| `task` | the agent's task in `doing`, if any |
| `state` | see below |
| `leadMinutes`, `undoSeconds`, `humanMinutes` | limits: 1–60, 10–600, 1–120 |
| `leadUntil`, `undoUntil`, `humanUntil` | end of each phase, once it has started |
| `leadQuestionId` | the question to the leads, while one of them can answer; not shown |
| `questionId` | the question to `human`, once asked |
| `answers` | every accepted answer: `by`, `verdict`, `reason`, `at` |
| `message` | what the agent is told when the action is denied or blocked |
| `serverRun` | the server run that created it (research R4); not shown |
| `createdAt`, `closedAt` | times |

## States

| From | Event | To |
|---|---|---|
| new | route `lead`, a lead is available, the caller is not a lead | `lead` |
| new | anything else | `human` |
| `lead` | lead approves | `undo` |
| `lead` | lead denies | `denied` |
| `lead` | lead escalates, limit passed, or no lead available | `human` |
| `undo` | human blocks or denies | `blocked` |
| `undo` | window over and `team permit` polls | `allowed` |
| `lead`, `undo`, `human` | human approves | `allowed` |
| `lead`, `human` | human denies | `denied` |
| `human` | limit passed | `denied` |
| any open state | 30 s without a poll, cancelled, or another server run | `denied` |

`allowed`, `denied` and `blocked` are final.

## Authority

| Action | Who |
|---|---|
| create, cancel | the agent itself, never the human |
| read one | the agent, the leads of its team, the human |
| list | the human: all; a lead: its team's; others: their own |
| approve, deny, escalate | a lead of the agent's team, not the agent itself, only in `lead`; reason required |
| approve, deny, block | the human, also with an answer token; reason optional |

A refused answer changes nothing and is recorded as an event, at most 10 a minute for one caller.
