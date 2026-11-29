# REST API additions (002)

Base and conventions as in `specs/001-team-messaging/contracts/rest-api.md`. All endpoints require
`Authorization: Bearer <token>`.

## Task comments (any project member)

| Method | Path | Body → Response | Notes |
|---|---|---|---|
| POST | `/projects/{pid}/tasks/{idOrNumber}/comments` | `AddCommentRequest{body}` → `201 TaskCommentDto` | `task_not_found`, `validation_error` (empty), `message_too_large` |
| GET | `/projects/{pid}/tasks/{idOrNumber}/comments` | → `TaskCommentDto[]` chronological | |

`TaskCommentDto { id, taskId, taskNumber, author, body, messageId, recipients[], createdAt }`

## Board (human only: other callers get `403 human_only`)

| Method | Path | Body → Response | Notes |
|---|---|---|---|
| POST | `/projects/{pid}/board/access` | → `201 BoardAccessDto{token, url}` | new board token (kind `board`); `url` = `<server>/board/{pid}#token=<token>` |
| DELETE | `/projects/{pid}/board/access` | → `204` | revokes every board token of the project |
| GET | `/projects/{pid}/board/view` | → `BoardViewDto` | see data-model.md |
| GET | `/projects/{pid}/messages` | `?agent=&thread=&type=&task=&before=<msgId>&limit=50` → `MessageDto[]` newest first | `limit` 1–200; does not touch receipts (FR-027) |

## Changed responses (additive)

- `TaskDto` gains `statusChangedAt` (UTC) and `blockedReason` (string|null) everywhere it is
  returned.
- `MessageDto.type` may be `comment`; `protocolVersion` of new messages is `"1.1"`.
- `GET /health` reports `protocolVersion: "1.1"`.

## Static board (no JSON)

| Method | Path | Response |
|---|---|---|
| GET | `/board/{pid}` | `text/html` (the page; no data inside, works for any pid; data needs the token) |
| GET | `/board/assets/{file}` | `text/css`, `text/javascript`, `image/svg+xml` |

Headers on `/board/**`: `Content-Security-Policy: default-src 'self'; script-src 'self';
style-src 'self'; connect-src 'self'; img-src 'self' data:; frame-ancestors 'none'`,
`X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer`, `Cache-Control: no-cache`.
Unknown asset → `404`.

## New error code

| code | HTTP | CLI exit | When |
|---|---|---|---|
| `human_only` | 403 | 3 | a board/feed endpoint called with a token that is not the human's |
