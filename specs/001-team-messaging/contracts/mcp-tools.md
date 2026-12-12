# MCP tools v1

> 002 additions (`add_comment`, `list_comments`): [`specs/002-web-board/contracts/mcp-tools.md`](../../002-web-board/contracts/mcp-tools.md).

Endpoint: `http://127.0.0.1:5199/mcp/{projectId}` (Streamable HTTP, stateful sessions). The
project is fixed by the URL. After `join` the MCP session is bound to the agent: the other tools
do not require identity. Each tool calls the same Core service as the REST endpoint shown
(SC-006). Errors: `isError: true` + JSON from `errors.md`. Output: JSON (same DTOs as REST).

| Tool | Parameters | REST equivalent | Description for the agent (summary) |
|---|---|---|---|
| `join` | `name`, `role`, `cliKind`, `team?` | `agents/join` | Join the team. Call it first; call it again if you get `not_joined`. |
| `whoami` | — | `agents/me` | Who you are, your team and the project. |
| `list_members` | `team?` | `GET agents` | Team members with role and status. |
| `set_status` | `status` | `PUT agents/me/status` | `idle` or `busy`. |
| `send_message` | `to[]`, `type`, `body`, `thread?`, `replyTo?`, `priority?`, `refs?`, `idempotencyKey?` | `POST messages` | Send a message. For a handoff, give the branch/commit and whether they are pushed. You can write to your team (`@<your-team>`); `@all` and other teams only if you are `lead`, otherwise write to the lead or to `human`. |
| `read_inbox` | `unackedOnly?`, `limit?`, `ack?` | `GET inbox` | Unacknowledged messages, directives first; `ack=true` also acknowledges them. |
| `ack_messages` | `ids[]` | `POST messages/ack` | Acknowledge the messages you handled. |
| `wait_for_messages` | `timeoutSeconds?` (1–60, default 50) | `GET inbox/wait` | Waits for new messages (never delivered): those already read and not acknowledged do not wake it. Blocks the session: prefer `team wait` in the background. |
| `get_thread` | `thread`, `replyTo?` | `GET threads/{thread}?replyTo=` | History of a conversation; with `replyTo`, only the replies to that message (since server 0.3). |
| `ask` | `to`, `body`, `thread?`, `timeoutSeconds?` (≤ 60) | `POST questions` | Ask a question and wait for the answer. |
| `answer` | `questionId`, `body` | `POST messages` (type `answer`, `replyTo`) | Answer a question. |
| `list_tasks` | `status?`, `assignee?`, `mine?` | `GET tasks` | Tasks on the project board. |
| `get_task` | `id` | `GET tasks/{id}` | Details and history. |
| `create_task` | `title`, `description?`, `assignee?`, `team?`, `dependsOn?`, `refs?` | `POST tasks` | Create a task (typically the lead). |
| `claim_task` | `id` | `POST tasks/{id}/claim` | Take a free task. |
| `assign_task` | `id`, `assignee` | `POST tasks/{id}/assign` | Assign a task. |
| `update_task_status` | `id`, `status`, `reason?` | `POST tasks/{id}/status` | Update the status; `blocked` requires a reason. |
| `publish_contract` | `name`, `content`, `summary?`, `description?` | `POST contracts/{name}/versions` | Publish a new version of an interface. |
| `get_contract` | `name`, `version?` | `GET contracts/{name}` | Read a contract. |
| `list_contracts` | — | `GET contracts` | |
| `subscribe_contract` | `name` | `POST contracts/{name}/subscribe` | Receive a message on every new version. |
| `reserve_files` | `patterns[]`, `reason?`, `ttlMinutes?` | `POST reservations` | Declare the files you are modifying. |
| `release_files` | `reservationId` | `DELETE reservations/{id}` | |
| `list_reservations` | — | `GET reservations` | |

The MCP *server instructions* (sent at initialization) summarize the rules of `TEAM.md`:
join → work → `send_message` at the end of each step → `read_inbox` between steps → directives
before everything → never end the turn without `team --as <name> wait` in the background → if the human talks to you directly, answer, then resume your role.
