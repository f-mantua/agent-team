# REST API changes (007, protocol 1.2)

All under `/projects/{projectId}`; errors use the existing error envelope. "Board" = board link
token (`AllowBoardLink`), "Answer" = answer token (`AllowAnswerToken`), "Human" = human session token.

## Board access (changed)

`POST /board/access` body (optional) `{ "answer": true, "answerHours": 8 }` → `201`
`{ token, url, answerToken?, answerExpiresAt? }`. Human only. `answerHours` 1–168, else
`validation_error`. The `url` fragment carries `#token=<board>[&answer=<answer>][&p=…]`.

`DELETE /board/access` → `204`; revokes board **and** answer tokens of the project.

## Open questions (new)

`GET /questions/open` — Human, Board. → `200 { "questions": [OpenQuestionDto] }`, oldest first.

```json
{ "question": MessageDto, "kind": "permission|question", "expiresAt": "…|null" }
```

## Answer (existing operation, new token kind)

`POST /questions/{questionId}/answer` body `{ "body": "yes" }` — Human, **Answer** (new), agents as
today. With an Answer token:
- `Origin` header must equal the server origin, `Content-Type: application/json`; else `403 forbidden_origin`.
- the question must be addressed to `human`; else `403 human_only`.
- The origin and content-type checks run before the body is read: a wrong Origin or content type is `403 forbidden_origin`,
  never `415`.
- An answer token is refused with `401 unauthorized` on every other endpoint, and when expired (the token is then deleted)
  or revoked.

New errors for answers from `human` to questions addressed to `human` (every surface):
- `409 already_answered` — details `{ questionId, answeredBy, answeredAt }`; message "question <id> was already answered by human at <time>."
- `409 question_expired` — details `{ questionId, expiresAt }` or `{ questionId, noticeId }`; message "question <id> expired at <time> (permission denied)." (the last words only for `perm-` threads)
- The rule is enforced in the same write as the insert of the answer, for every way of sending an answer from `human`
  (this endpoint, `POST /messages` with type answer, MCP, CLI): two at once leave exactly one.

## Runner log (new)

`POST /agents/{name}/runner-log` — only the agent itself (session token of `{name}`); else `403`.

```json
{ "runnerStartedAt": "…", "gap": 0,
  "lines": [ { "at": "…", "turn": 3, "kind": "cli|runner", "text": "…" } ],
  "turns": [ { "turn": 3, "startedAt": "…", "endedAt": "…|null", "outcome": "ok|…|null",
               "exitCode": 0, "costUsd": 0.12 } ] }
```
≤200 lines per call and ≤50 turns (`validation_error` beyond); `text` over 4000 chars is cut (ending ` …[cut]`).
`gap` (lines the runner dropped) becomes a `gap` line before the batch; a line of kind `gap` in `lines` is refused.
Error for another agent or the human: `403 forbidden`. → `202 { "lastSeq": n }` (0 when no line was stored).

`GET /agents/{name}/runner-log?after=<seq>&limit=<1..2000, default 500>` — Human, Board, the agent
itself. → `{ "lines": [ { seq, at, turn, kind, text } ], "hasRunner": bool }` (`hasRunner` false
when nothing was ever uploaded).

`GET /agents/{name}/runner-turns` — same access (another agent: `403 forbidden`; unknown agent `404 agent_not_found`)
→ `{ "turns": [RunnerTurnDto] }`, newest first, ≤50. A turn is `{ turn, runnerStartedAt, startedAt, endedAt|null,
outcome|null, exitCode|null, costUsd|null }`; `runnerStartedAt` is filled by the server.

## Events (SSE `GET /events/stream`)

New transient kinds (not in `GET /events`, not persisted):
- `runner.log` `{ agent, lines:[…with seq] }` and `runner.turn` `{ agent, turn:{…} }` (in `EventDto.data`; `actor` and
  `subjectId` = the agent; sent without an SSE `id:` line) — only when the stream is opened with `include=runner`
  (Human/Board; an agent gets `403 human_only`) and, if `agent=` given, for that agent.
- `question.closed` `{ questionId, state: answered|expired }` — persisted like other events, emitted
  when an answer/expiry notice replies to an open question, or by a sweep when `expiresAt` passes
  (sweep every 10 s while the server runs). Data `{ questionId, state }`. A late expiry notice after the sweep announced
  the same question can emit a second `expired`: a consumer treats the event as idempotent.
A `message.sent` of a `question` to `human` is the "question opened" signal (existing).
