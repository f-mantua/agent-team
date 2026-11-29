# MCP tool additions (002)

Same conventions as `specs/001-team-messaging/contracts/mcp-tools.md` (session bound by `join`,
errors as `isError` + error JSON, same DTOs as REST).

| Tool | Parameters | REST equivalent | Description for the agent (summary) |
|---|---|---|---|
| `add_comment` | `task` (T-n or id), `body` | `POST tasks/{id}/comments` | Comment on a task. The assignee, the team lead and earlier commenters receive it as a `comment` message in thread `task-<T-n>`. Use it for remarks about a task instead of a loose message. |
| `list_comments` | `task` | `GET tasks/{id}/comments` | All comments on a task, oldest first. |

Board endpoints have no MCP tools (they are for the human).

Server instructions gain one rule: "A message of type `comment` is a remark on a task you are
involved in: read the task's comments (`list_comments`), act on them, and reply with
`add_comment` on the same task."
