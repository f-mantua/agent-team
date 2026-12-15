# REST API v1

> 002 additions (board access, board view, message feed, task comments): [`specs/002-web-board/contracts/rest-api.md`](../../002-web-board/contracts/rest-api.md).

Base: `http://127.0.0.1:5199/api/v1`. camelCase JSON. Auth: `Authorization: Bearer <token>` on
all `projects/{projectId}/...` endpoints except `join`. The token determines the calling agent
("me"). Errors: see `errors.md`. DTOs: names in parentheses, defined in `AgentTeam.Contracts`.

## Instance and projects

| Method | Path | Body → Response | Notes |
|---|---|---|---|
| GET | `/health` | → `{status, version, protocolVersion}` | no auth |
| POST | `/projects` | `InitProjectRequest{name, rootPath, board{provider, settings}}` → `201 InitProjectResponse{project, humanToken}` | no auth; also creates the `default` team and the `human` agent; `409 project_name_conflict` with `suggestion` |
| GET | `/projects` | → `ProjectSummary[]` | no auth (loopback only in v1) |
| GET | `/projects/{projectId}` | → `ProjectDto` | |
| PATCH | `/projects/{projectId}/board` | `BoardConfig` → `ProjectDto` | provider change |

## Teams and agents

| Method | Path | Body → Response | Notes |
|---|---|---|---|
| POST | `/projects/{pid}/teams` | `{name, lead?}` → `201 TeamDto` | |
| GET | `/projects/{pid}/teams` | → `TeamDto[]` (with members and status) | |
| PUT | `/projects/{pid}/teams/{team}/lead` | `SetTeamLeadRequest{lead}` → `TeamDto` | `human` or a `lead` only; `lead: null` removes it |
| POST | `/projects/{pid}/agents/join` | `JoinRequest{name, team?, role, cliKind}` → `JoinResponse{agent, token, resumed}` | no auth; resume if the name exists with the same role/team |
| GET | `/projects/{pid}/agents` | `?team=` → `AgentDto[]` | |
| GET | `/projects/{pid}/agents/me` | → `AgentDto` | |
| PUT | `/projects/{pid}/agents/me/status` | `{status: idle\|busy}` → `AgentDto` | |
| POST | `/projects/{pid}/agents/me/leave` | → `204` | |

## Messages

| Method | Path | Body → Response | Notes |
|---|---|---|---|
| POST | `/projects/{pid}/messages` | `SendMessageRequest{to[], type, body, thread?, replyTo?, priority?, refs?, idempotencyKey?}` → `201 MessageDto` | `200` + the same message if the idempotencyKey was already seen |
| GET | `/projects/{pid}/inbox` | `?unackedOnly=true&limit=50&ack=false` → `MessageDto[]` (with `receipt`) | FR-011 order; sets `deliveredAt`; `ack=true` also acknowledges the returned messages |
| GET | `/projects/{pid}/inbox/wait` | `?timeoutSeconds=60` (1–120) → `200 MessageDto[]` \| `204` | long-poll; wakes up only for never-delivered messages and returns only those; no implicit ack; `503 server_unreachable` if the server shuts down during the wait |
| POST | `/projects/{pid}/messages/{id}/ack` | → `204` | idempotent |
| POST | `/projects/{pid}/messages/ack` | `{ids[]}` → `204` | |
| GET | `/projects/{pid}/messages/{id}` | → `MessageDto` (+ `receipts[]` if sender) | |
| GET | `/projects/{pid}/threads/{thread}?replyTo=<id>` | → chronological `MessageDto[]`; with `replyTo` (optional, since server 0.3): only the thread's messages whose `replyTo` is `<id>` | same auth and visibility as the whole thread; an id with no replies there gives `[]`; an empty or blank `replyTo`, or one given more than once, is a `validation_error` (field `replyTo`; pr-t14 review 3) |
| POST | `/projects/{pid}/questions` | `AskRequest{to, body, thread?, timeoutSeconds (1–120)}` → `200 {question, answer}` \| `202 {question}` on timeout | the answer is an `answer` with `replyTo = question.id` |

## Task board

| Method | Path | Body → Response | Notes |
|---|---|---|---|
| POST | `/projects/{pid}/tasks` | `CreateTaskRequest{title, description?, assignee?, team?, dependsOn?[], refs?, externalId?, externalUrl?}` → `201 TaskDto` | |
| GET | `/projects/{pid}/tasks` | `?status=&assignee=&team=&mine=true` → `TaskDto[]` | |
| GET | `/projects/{pid}/tasks/{idOrNumber}` | → `TaskDto` (+ `history[]`) | accepts `T-12` |
| POST | `/projects/{pid}/tasks/{id}/claim` | `{expectedVersion?}` → `TaskDto` | `409 task_already_claimed` |
| POST | `/projects/{pid}/tasks/{id}/assign` | `{assignee}` → `TaskDto` | |
| POST | `/projects/{pid}/tasks/{id}/status` | `{status, reason?, expectedVersion?}` → `TaskDto` | `blocked` requires `reason` |

## Contracts

| Method | Path | Body → Response |
|---|---|---|
| POST | `/projects/{pid}/contracts/{name}/versions` | `{content, summary?, description?}` → `201 ContractVersionDto` |
| GET | `/projects/{pid}/contracts` | → `ContractDto[]` |
| GET | `/projects/{pid}/contracts/{name}` | `?version=` → `ContractVersionDto` (default latest) |
| POST | `/projects/{pid}/contracts/{name}/subscribe` | → `204` |
| DELETE | `/projects/{pid}/contracts/{name}/subscribe` | → `204` |

## File reservations

| Method | Path | Body → Response |
|---|---|---|
| POST | `/projects/{pid}/reservations` | `{patterns[], reason?, ttlMinutes? (default 120)}` → `201 ReservationDto` \| `409 reservation_conflict` |
| GET | `/projects/{pid}/reservations` | `?active=true` → `ReservationDto[]` |
| DELETE | `/projects/{pid}/reservations/{id}` | → `204` (owner or `human` only) |

## Events

| Method | Path | Notes |
|---|---|---|
| GET | `/projects/{pid}/events` | `?after=<ulid>&limit=` → `EventDto[]` |
| GET | `/projects/{pid}/events/stream` | SSE; filters `team, agent, thread, type`; `Last-Event-ID` to resume; each event `data` = `EventDto` (for `message.sent` it includes the `MessageDto`) |
