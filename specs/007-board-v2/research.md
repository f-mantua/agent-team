# Research: Board v2 (007)

Decisions taken before design. Human decisions of 2026-12-18 are marked (H).

## R1 Answer token (H)

- **Decision**: new `TokenKind.Answer` in `agent_tokens` (agent always `human`, one project), with
  `expires_at`. Created by `team board --web --answer [--answer-hours N]` (default 8, 1–168), next to
  the board link token. Accepted only on endpoints marked `AllowAnswerToken` (the answer endpoint
  and nothing else); every other endpoint refuses it like a board token is refused today
  (`AgentAuthFilter`). `team board --web --revoke` revokes board **and** answer tokens.
  Expired tokens are refused with `unauthorized` + reason `expired` and purged lazily.
- **Rationale**: same storage and auth path as the 002 board token (one filter, one table), smallest
  new surface; the board link stays read-only (FR-006).
- **Alternatives**: board token with an answer scope (rejected by the human: leaking the link
  would let anyone answer); a human session token in the browser (too wide: it can do anything).

## R2 Token in the page, never in the address

- **Decision**: the CLI puts it in the fragment as today's board token (`#token=…&answer=…`); the page
  reads the fragment once, stores both in `sessionStorage` per project (006 US5 registry) and clears
  the fragment with `history.replaceState`. Answer requests carry it as `Authorization: Bearer`.
- **Rationale**: fragments are never sent to the server nor logged; consistent with 002/006.

## R3 Origin / anti-forgery

- **Decision**: the answer endpoint requires `Origin` equal to the server's own origin (scheme+host+
  port) and a bearer token (not a cookie). No cookies are used at all, so classic CSRF does not
  apply; the Origin check stops a foreign page holding a leaked token from using the human's
  browser context, and blocks `text/plain` simple requests (JSON content type required).
- **Alternatives**: CSRF token (needless without cookies).

## R4 Open questions: what is "open"

- **Decision**: a question is open when it is a `question` whose recipients include `human`, and
  there is no message with `replyTo` = its id that is either an `answer` from `human` or a runner
  expiry notice (`status` from the asker with body `permission question <id> expired: denied`,
  feature 005), and its `expiresAt` (R5) has not passed. Computed by a new store query
  (`Messages.OpenQuestionsToHumanAsync`), indexed on `reply_to`.
- **Rationale**: no new state table; the message log stays the single source of truth.

## R5 Expiry of permission questions — protocol 1.2 (additive)

- **Decision**: messages get an optional `expiresAt` (only meaningful on `question`). `team permit`
  sets it to question time + `permissionTimeoutMinutes`. Older servers ignore an unknown field →
  permit keeps working (FR-021); the board then shows no countdown. Protocol version `1.2`, minor,
  additive.
- **Alternatives**: parse the timeout from the body (fragile); a separate permission table (more state).

## R6 Answer at most once (FR-005)

- **Decision**: `QuestionService.AnswerAsync`, when the caller is `human` and the question is
  addressed to `human`, refuses with new error `already_answered` (409) if an answer from `human`
  or an expiry notice already replies to it, and `question_expired` (409) if `expiresAt` passed.
  Check and insert in one store transaction (two browsers → exactly one wins). Applies to every
  surface (CLI, MCP, REST, web) — same operation (FR-004). Agents' answers to agents are unchanged.
- **Risk**: today a human could answer twice in the CLI; this becomes an error with a clear message
  (documented in the CLI contract).

## R7 Runner log upload (H)

- **Decision**: the runner (`RunnerLoop`) gets a `RunnerLogUploader`: each entry it appends to
  `log.jsonl` is turned into the **readable line** with the same function `team logs` uses
  (`LogsCommand` describe path, extracted to a shared `RunnerLogText` so there is no copy) and
  queued; a background loop posts batches (≤200 lines or every 500 ms) to
  `POST /projects/{p}/agents/{name}/runner-log` with the agent's session token. Turn start/end
  entries also produce a turn summary. Queue bound 1000 lines: when full, the oldest are dropped and
  the next batch carries `gap: <n>`. Server unreachable / 404 (old server) → retry with backoff, never
  blocks the turn; 404 → disabled for the runner's life (FR-021). Raw CLI JSON is never sent.
- **Alternatives**: server reads local files (server may run elsewhere, e.g. Docker); runner pushes
  over the SSE channel (no write channel exists).

## R8 Storage and live delivery of log lines

- **Decision**: table `runner_log_lines` (project, agent, seq, at, turn, kind, text) capped at 2000 per
  agent (delete older on insert, same transaction) and `runner_turns` (last 50 per agent). Not
  written to the durable `events` table. Live delivery: `EventStream.Publish` of transient events
  `runner.log` (batch) and `runner.turn`, delivered on the existing SSE stream only to human/board
  subscribers who ask for them (`include=runner&agent=<name>`), so agents' streams and the main feed
  are not flooded.
- **Rationale**: bounded size (FR-017); reuse of SSE and reconnect logic of 002.

## R9 Reading the log

- **Decision**: `GET /projects/{p}/agents/{name}/runner-log?after=<seq>&limit=` and
  `GET …/runner-turns`, allowed for human tokens and board links (`AllowBoardLink`), refused to
  agents other than the agent itself (FR-019). Text is stored as received and escaped at display
  (FR-020); the server rejects lines over 4000 chars by truncating with ` …[cut]`.

## R10 Web routing (no build)

- **Decision**: hash-free path routing on the server: `/board/{pid}` (Overview), `/board/{pid}/kanban`,
  `/questions`, `/agents`, `/agents/{name}`, `/feed` all serve the same `index.html`
  (`BoardStaticFiles` fallback); `board.js` reads `location.pathname`, `history.pushState` on menu
  clicks, `popstate` for back/forward. New modules `router.js`, `questions.js`, `agents.js`,
  `agentview.js`; existing `kanban.js`, `feed.js`, `team.js`, `detail.js` are reused as view parts.
- **Rationale**: deep links without tokens (FR-012), no framework, same plain-JS style as 002.

## R11 Escaping

- **Decision**: all agent text through the existing `dom.js` text-node helpers (never `innerHTML`);
  log lines additionally: control chars shown as `\uXXXX`, one line, cut at 2000 chars with `…`.
  Hostile-text Playwright test reuses the 002/006 corpus.

## R12 Ownership split

- **be-dev**: R1–R9 (Core, Storage migration 0004, Server endpoints/filters, protocol 1.2, permit
  `expiresAt`, runner uploader, CLI `--answer`).
- **fe-dev**: R10–R11 (wwwroot views, routing, Playwright tests), against the contracts with a fake
  server state from the existing Board.Tests fixture; can start on US2 at once, US1/US3 UI against
  the contracts while be-dev builds the endpoints.
