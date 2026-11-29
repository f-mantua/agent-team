# Research: Web Board (002)

Decisions taken while planning. Format: Decision / Rationale / Alternatives considered.

## R1. How the page is built and served

- **Decision**: Static files (`index.html`, `board.css`, `board.js`, a few ES modules) live in
  `src/AgentTeam.Server/Board/wwwroot/`, are compiled into the server assembly as embedded
  resources (`Microsoft.Extensions.FileProviders.Embedded`, `ManifestEmbeddedFileProvider`) and
  served by the same Kestrel host: `GET /board/{projectId}` → `index.html`,
  `GET /board/assets/{file}` → assets. Plain modern JavaScript (ES2022 modules, `fetch`, DOM APIs),
  no framework, no bundler, no npm.
- **Rationale**: Spec FR-001 (same process, no build step); constitution V (simplicity, one
  process, `dotnet tool` distribution keeps working: the files travel inside the DLL).
- **Alternatives**: Blazor Server/WASM (heavy, second programming model, larger tool); a React/Vite
  SPA (needs Node toolchain and a build step); server-rendered Razor pages with htmx (htmx would be
  a vendored dependency and live updates still need JS); serving files from disk next to the tool
  (fragile path resolution for a global tool).

## R2. Authorizing the browser

- **Decision**: A dedicated **board token**: a normal session token of the `human` agent with kind
  `board`, stored in `agent_tokens` (new column `kind`, default `session`). `team board --web`
  calls `POST /projects/{pid}/board/access` with the human's token, receives a fresh board token
  and opens `http://127.0.0.1:5199/board/{pid}#token=<token>`. The token travels in the URL
  **fragment** (never sent to the server, not in server logs); `board.js` moves it to
  `sessionStorage`, removes it from the address bar with `history.replaceState`, and sends it as
  `Authorization: Bearer` on every request. `DELETE /projects/{pid}/board/access`
  (`team board --web --revoke`) revokes all board tokens of the project; ordinary human sessions
  are unaffected. Only `human` may create or revoke board access.
- **Rationale**: Reuses the existing multi-token model (research 001, "multi-session tokens"),
  satisfies FR-003 (per project, revocable), works with the existing auth middleware unchanged.
- **Alternatives**: cookie session (needs CSRF protection and a login page; not needed while
  everything is loopback and read-only); passing the human's main token in the URL (not revocable
  without breaking the CLI); token in the query string (ends up in history and logs).

## R3. Live updates in the browser

- **Decision**: Reuse `GET /events/stream` (SSE). Because `EventSource` cannot send an
  `Authorization` header, the page reads the stream with `fetch` + `ReadableStream` and parses SSE
  frames itself (≈40 lines), tracking the last event id; on disconnect it shows a banner, retries
  with backoff (1 s → 10 s) and resumes with `Last-Event-ID` (catch-up without duplicates, already
  guaranteed server-side). Agent status (`waiting` / `offline`) also changes without events (a wait
  starts/ends, inactivity), so the team panel additionally refreshes `GET /board/view` every 5 s
  and on every relevant event (throttled to once per second).
- **Rationale**: no new server push mechanism (spec assumption), FR-007/011/012 (≤ 3 s), FR-025.
- **Alternatives**: `EventSource` with token in query string (leaks token, see R2); WebSockets or
  SignalR (new transport for no gain); pure polling (higher latency, more load).

## R4. Board view endpoint

- **Decision**: One aggregated read endpoint `GET /projects/{pid}/board/view` (human only) that
  returns, consistently from one store read: tasks (with `statusChangedAt`, `blockedReason`,
  unresolved dependencies), agents (with live status, `currentTasks`, active reservations,
  `unackedCount`), teams with leads. The page loads it once and then patches it from events.
- **Rationale**: one round trip at open (SC-001, SC-007); unacknowledged counts and current tasks
  are not available from existing endpoints; keeps the page dumb (constitution II: no domain
  logic in adapters — "needs attention" is computed in the Core).
- **Alternatives**: composing 4 existing endpoints from the browser (no unacked counts, more
  logic in JS); adding fields to `GET /agents` for every caller (leaks other agents' inbox
  counters to agents).

## R5. Message feed

- **Decision**: New human-only endpoint `GET /projects/{pid}/messages` with filters
  `agent` (sender or recipient), `thread`, `type`, `task` (refs the task or is in its comment
  thread), paging `before=<messageId>&limit=` (newest first, max 200). Agents calling it receive
  `403 human_only` (new error code). Live additions come from `message.sent` events, filtered in the
  page with the same rules.
- **Rationale**: FR-012–FR-014, FR-023 ("related messages"); principle VII (the human sees all
  the traffic) while agents keep seeing only their own messages.
- **Alternatives**: deriving the feed from `GET /events` (mixed event kinds, paging by event id,
  no filters); letting agents read all traffic (changes the privacy model of the protocol).

## R6. Task comments in the protocol

- **Decision**: New message type **`comment`** and protocol version **1.1** (backward-compatible
  addition per protocol §9: clients ignore unknown values they do not handle). A comment is stored
  in a new table `task_comments` and, in the same transaction, produces one message of type
  `comment`, thread `task-<number>` (e.g. `task-T-3`), `refs: [task:T-3]`, body = comment text,
  sent by the author to the recipients of FR-018. A new event `task.commented` is recorded.
  Surfaces: REST `POST/GET /tasks/{id}/comments`; MCP `add_comment`, `list_comments`; CLI
  `team task comment <T-n> "<text>"`, `team task comments <T-n>`.
- **Rationale**: delivery, wake-up, ack and idempotency come for free from the message pipeline
  (SC-005); a dedicated table makes listing per task cheap and keeps comments immutable.
- **Alternatives**: comments as plain `info` messages (agents cannot tell them apart, no per-task
  list); comments only in the task table without messages (agents would not be woken up).

## R7. Board-specific task data

- **Decision**: Add to `TaskDto` (additive): `statusChangedAt` (time of the last status change,
  from task history) and `blockedReason` (reason of the transition into `blocked`, null otherwise).
  Add to `AgentDto` nothing; board-only fields live in `BoardAgentDto` (R4).
- **Rationale**: "time in status" and "blocked reason" on cards (FR-006) without loading full
  history for every task; useful for CLI and MCP too.
- **Alternatives**: computing in the page from history (requires history for all tasks).

## R8. Rendering safety

- **Decision**: The page never uses `innerHTML` with data: all text goes through `textContent`
  / `document.createElement`. The server sends a strict `Content-Security-Policy` for board
  routes (`default-src 'self'; script-src 'self'; style-src 'self'; connect-src 'self';
  frame-ancestors 'none'`), `X-Content-Type-Options: nosniff` and `Referrer-Policy: no-referrer`.
- **Rationale**: SC-008 / FR-015; defence in depth even on loopback.

## R9. Testing the page (TDD)

- **Decision**:
  - Server-side behaviour (comments, recipients, board view, feed, board access, static file
    serving, headers) — xUnit as usual: Core unit tests, Storage tests, REST/MCP contract tests,
    CLI tests, E2E.
  - Page behaviour — **browser tests with Microsoft.Playwright** (headless Chromium) in a new test
    project `tests/AgentTeam.Board.Tests`, against an in-process server on a real loopback port:
    board renders, card moves on events, team panel highlights, feed filters, reconnect, comment
    from the page, hostile content not executed. If the Chromium browser is not installed the tests
    are reported as **skipped** (not passed) with the install command; `scripts/check.sh` gains an
    optional `--browser` flag that installs Chromium once.
- **Rationale**: constitution IV (every scenario tested end-to-end) without forcing a browser on
  every contributor machine; Playwright .NET needs no Node toolchain in the repo.
- **Alternatives**: no browser tests (page untested — rejected); Selenium (heavier setup); a JS
  unit-test runner (needs Node, contradicts R1).

## R10. CLI

- **Decision**: `team board --web` (open, print the link; `--no-open` only prints it) and
  `team board --web --revoke`. Opening the browser: `xdg-open` (Linux), `wslview` or
  `cmd.exe /c start` (WSL), `open` (macOS), `start` (Windows); failures fall back to printing the
  link. The opener is injectable (`CliEnvironment`) for tests.
- **Rationale**: FR-002, SC-001; WSL is the owner's main environment.
