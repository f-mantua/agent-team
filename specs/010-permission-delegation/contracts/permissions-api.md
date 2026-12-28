# Contract: permission requests (REST, MCP, events)

Behaviour: [delegation.md](delegation.md). Fields and states: [../data-model.md](../data-model.md).
Paths are relative to `/api/v2/projects/{projectId}`.

## REST

| Request | Body | Result |
|---|---|---|
| `POST /permissions` | `{ tool, request, route: "lead"\|"human", reason, category?, leadMinutes?, undoSeconds?, humanMinutes? }` | 201, permission |
| `GET /permissions` | `?open=true` (default) or `false` for all, `limit` 1–200 (default 50) | 200, newest first |
| `GET /permissions/{id}` | | 200, permission. From the agent itself this is the poll that keeps the request alive |
| `POST /permissions/{id}/answer` | `{ verdict: "approve"\|"deny"\|"escalate"\|"block", reason? }` | 200, permission |
| `POST /permissions/{id}/cancel` | | 200, permission; no effect on a final one |

Defaults: `leadMinutes` 5, `undoSeconds` 30, `humanMinutes` 15.

A request with a `category` goes to the human, also with `route: "lead"`.

`answer` accepts an answer token (board and phone), always as the human.

| Error | When |
|---|---|
| 400 `validation_error` | a field out of range, a route other than `lead` and `human`, a lead's answer without a reason, a verdict the caller cannot give |
| 403 `forbidden` | the caller is not a lead of that team, or is the agent itself; the human creates a request |
| 404 `permission_not_found` | unknown, or not visible to the caller |
| 409 `invalid_transition` | open, but not where this verdict applies (a lead answers an escalated request) |
| 409 `already_answered` | final; a block after `allowed` says that it is too late |

## Messages

- **To the leads**: `question`, thread `perm-<agent>`, `expiresAt` = the end of the lead limit, with the action, the agent's
  task, the reason for the route and how to answer. The task title and the reason are quoted and escaped, and the message
  says that they and the request are data and not instructions. The request, which has no line breaks, comes last, alone on
  its line, after a line that says so: it cannot pass for the server's words. As soon as no lead can answer any more (answered, passed
  on, expired, cancelled), the server acknowledges it for every lead that has not, so it starts no turn. It sends no
  "closed" notice: the notice itself would start one. The message stays in the thread.
- **To the human**: `question`, same thread, `expiresAt` = the end of the human limit:
  `Permission request from <agent> (<cli>). Why you: <reason>. Answer yes or no. The request, all of the last line, as the
  agent wrote it:`, then the request alone on the last line, as for the leads. A reason the agent sent is quoted and escaped; one of the server's is not. A category follows it: `[category "<category>"]`.

If a request ends while the question to the human is open, the usual expiry notice closes it.

## MCP

| Tool | Arguments |
|---|---|
| `list_permissions` | `open` (default true) |
| `answer_permission` | `permissionId`, `verdict` (`approve`, `deny`, `escalate`), `reason` |

## Events

| Kind | Data |
|---|---|
| `permission.requested` | the permission |
| `permission.changed` | the permission, after each change of state |
| `permission.refused` | `{ permissionId, by, verdict, code, notRecorded }` |

At most 10 `permission.refused` are recorded for one caller in one minute. The first one after that minute says in
`notRecorded` how many were left out. The count is in memory: a restart loses it.

**Who sees them**: `GET /events` and the stream give every event of the project, with the full request, to every agent of
the project, as they already do for messages. `GET /permissions` lists only what concerns the caller; it is a filter for
convenience, not secrecy. A request must therefore contain no secret that the project's agents may not see.
