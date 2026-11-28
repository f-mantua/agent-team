# Data Model: Web Board (002)

Changes relative to `specs/001-team-messaging/data-model.md`. All new data is project-scoped
(every query takes `project_id`, constitution "Technical Constraints").

## New entity: TaskComment

| Field | Type | Rules |
|---|---|---|
| `projectId` | ULID | required |
| `id` | ULID | server-assigned, sortable |
| `taskId` | ULID | existing task of the same project (`task_not_found` otherwise) |
| `author` | agent name | the caller (`human` or an agent) |
| `body` | string | 1 … 64 KB after trim (`validation_error` / `message_too_large`) |
| `messageId` | ULID? | the `comment` message created with it; null when no message is sent (see "Comment delivery") |
| `createdAt` | UTC | server time |

Immutable: no update or delete operation exists. Ordered by `id`.

Storage (migration `0003_board.sql`):

```sql
CREATE TABLE task_comments (
    project_id  TEXT NOT NULL REFERENCES projects(id),
    id          TEXT NOT NULL,
    task_id     TEXT NOT NULL,
    author      TEXT NOT NULL,
    body        TEXT NOT NULL,
    message_id  TEXT,          -- null when nobody had to be notified (human commenting alone)
    created_at  TEXT NOT NULL,
    PRIMARY KEY (project_id, id),
    FOREIGN KEY (project_id, task_id) REFERENCES tasks(project_id, id)
);
CREATE INDEX ix_task_comments_task ON task_comments(project_id, task_id, id);
ALTER TABLE agent_tokens ADD COLUMN kind TEXT NOT NULL DEFAULT 'session';
```

### Comment delivery (FR-018)

Recipients = { task.assignee, lead(task.team ?? "default"), authors of earlier comments }
− { author } − { null }, de-duplicated. If empty and author ≠ `human` → { `human` }.
If empty and author = `human` → no message is sent, the comment is still stored (the human is the
only one concerned).

The message: `type = comment`, `from = author`, `to = recipients`, `thread = "task-" + number`
(e.g. `task-T-3`), `refs = [task:T-3]`, `body = "[T-3 <title>] <comment text>"`, priority
`normal`. Event `task.commented` with `{ taskId, number, commentId, messageId, author }`.

## Changed: Message

- `type` gains `comment` (protocol 1.1). `protocolVersion` of new messages = `"1.1"`; stored
  `"1.0"` messages are returned unchanged.

## Changed: AgentToken

- New `kind`: `session` (default, from join) | `board` (from board access, agent always `human`).
- `leave` of `human` is not possible; board tokens are revoked only by board-access revocation.

## Changed: Task (DTO only, derived)

- `statusChangedAt`: `createdAt` of the last history entry that changed `status` (or task
  `createdAt`).
- `blockedReason`: reason of the last transition into `blocked` while status is `blocked`, else null.

## Derived: BoardView (not stored)

```
BoardView {
  project: ProjectDto,
  generatedAt: UTC,
  lastEventId: ULID?,                 // stream resumes from here
  teams: [{ name, lead }],
  tasks: [TaskDto + { openDependencies: ["T-2", …], commentCount: int }],
  agents: [BoardAgentDto]
}
BoardAgentDto = AgentDto + {
  currentTasks: ["T-3", …],           // assigned tasks in doing
  reservations: [{ id, patterns, expiresAt }],
  unackedCount: int,                  // receipts with ackedAt null
  needsAttention: bool,               // offline, or unackedCount > 0 and status ≠ waiting
  attentionReason: "offline" | "unread_not_waiting" | null
}
```

`human` is excluded from `agents`. `commentCount` is the number of the task's comments (one grouped
count per project, `ICommentRepository.CountByTaskAsync`). Computed in the Core (`BoardService`) from
a single store read.

## Feed query (human only)

`MessageQuery { agent?, thread?, type?, task?, before?, limit (1–200, default 50) }` →
messages newest first. `agent` matches sender or recipient; `task` (number or id) matches messages
with a `task` ref to it or in thread `task-<number>`.
