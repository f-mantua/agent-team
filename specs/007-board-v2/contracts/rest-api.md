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
- the question must be addressed to `human`; else `403 forbidden`.

New errors for answers from `human` to questions addressed to `human` (every surface):
- `409 already_answered` — `{ answeredBy, answeredAt }`
- `409 question_expired` — `{ expiresAt }` or expiry notice id

## Runner log (new)

`POST /agents/{name}/runner-log` — only the agent itself (session token of `{name}`); else `403`.

```json
{ "runnerStartedAt": "…", "gap": 0,
  "lines": [ { "at": "…", "turn": 3, "kind": "cli|runner", "text": "…" } ],
  "turns": [ { "turn": 3, "startedAt": "…", "endedAt": "…|null", "outcome": "ok|…|null",
               "exitCode": 0, "costUsd": 0.12 } ] }
```
≤200 lines per call (`validation_error` beyond); `text` over 4000 chars is cut. → `202 { "lastSeq": n }`.

`GET /agents/{name}/runner-log?after=<seq>&limit=<1..2000, default 500>` — Human, Board, the agent
itself. → `{ "lines": [ { seq, at, turn, kind, text } ], "hasRunner": bool }` (`hasRunner` false
when nothing was ever uploaded).

`GET /agents/{name}/runner-turns` — same access → `{ "turns": [RunnerTurnDto] }`, newest first, ≤50.

## Events (SSE `GET /events/stream`)

New transient kinds (not in `GET /events`, not persisted):
- `runner.log` `{ agent, lines:[…with seq] }` and `runner.turn` `{ agent, turn:{…} }` — only when the
  stream is opened with `include=runner` (Human/Board) and, if `agent=` given, for that agent.
- `question.closed` `{ questionId, state: answered|expired }` — persisted like other events, emitted
  when an answer/expiry notice replies to an open question, or by a sweep when `expiresAt` passes
  (sweep every 10 s while the server runs).
A `message.sent` of a `question` to `human` is the "question opened" signal (existing).
