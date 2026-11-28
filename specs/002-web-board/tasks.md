---
description: "Task list for 002 Web Board"
---

# Tasks: Web Board

**Input**: Design documents from `/specs/002-web-board/`

**Prerequisites**: [plan.md](plan.md), [spec.md](spec.md), [research.md](research.md),
[data-model.md](data-model.md), [contracts/](contracts/), [quickstart.md](quickstart.md)

**Tests**: REQUIRED. Constitution IV (strict TDD): every implementation task is preceded by its
test task, and the test MUST be seen failing (red) before implementing.

**Organization**: by user story (spec.md). Paths are relative to the repository root.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: can run in parallel (different files, no dependency on incomplete tasks)
- **[Story]**: US1–US5 from spec.md

---

## Phase 1: Setup

- [x] T001 Add `Microsoft.Extensions.FileProviders.Embedded` and `Microsoft.Playwright` to Directory.Packages.props (versions ≥ 2 weeks old); reference the first from src/AgentTeam.Server/AgentTeam.Server.csproj with `GenerateEmbeddedFilesManifest=true` and `EmbeddedResource Include="Board/wwwroot/**"`
- [x] T002 [P] Create test project tests/AgentTeam.Board.Tests (xunit v3, MTP, references Server and Microsoft.Playwright), add it to AgentTeam.slnx
- [x] T003 [P] Add `--browser` flag to scripts/check.sh: installs Playwright Chromium once (via the Playwright program in the built Board.Tests output) and runs browser tests; without the flag browser tests report as skipped

---

## Phase 2: Foundational (blocking)

**Protocol first (constitution I)**

- [ ] T004 Apply [contracts/protocol-1.1.md](contracts/protocol-1.1.md) to docs/protocol/v1.md and docs/protocol/message.schema.json (and its copy in specs/001-team-messaging/contracts/); add `human_only` to specs/001-team-messaging/contracts/errors.md
- [ ] T005 [P] Test: protocol version is "1.1", `MessageType.Comment` serializes as `comment`, schema accepts a `comment` message and protocolVersion 1.0/1.1, `human_only` maps to 403/exit 3, in tests/AgentTeam.Core.Tests/ProtocolTests.cs and tests/AgentTeam.Server.Tests/ErrorCatalogTests.cs
- [ ] T006 Implement: `Protocol.Version = "1.1"`, `MessageType.Comment` in src/AgentTeam.Contracts/Enums.cs; `ErrorCodes.HumanOnly` + catalog entry in src/AgentTeam.Contracts/Errors.cs and ErrorCatalog.cs; update existing tests that hard-code "1.0" for new messages

**Shared contracts (before parallel work)**

- [ ] T007 Add DTOs per [contracts/rest-api.md](contracts/rest-api.md) and [data-model.md](data-model.md): `AddCommentRequest`, `TaskCommentDto`, `BoardAccessDto`, `BoardViewDto`, `BoardAgentDto`, `BoardTaskDto` (TaskDto + openDependencies), `MessageQuery` in src/AgentTeam.Contracts/Dtos/Board.cs and Dtos/Comments.cs; add `StatusChangedAt`, `BlockedReason` to `TaskDto` (data-model.md Task.statusChangedAt, Task.blockedReason) in Dtos/Tasks.cs
- [ ] T008 [P] Add routes `TaskComments`, `BoardAccess`, `BoardView`, `MessagesFeed`, `BoardPage`, `BoardAssets` and MCP names `add_comment`, `list_comments` in src/AgentTeam.Contracts/Routes.cs; event kind `task.commented` with the other event kinds

**Storage**

- [ ] T009 Test (red): migration 0003 creates `task_comments` (data-model.md TaskComment) and `agent_tokens.kind` defaulting to `session` on an existing 0002 database, in tests/AgentTeam.Storage.Sqlite.Tests/MigrationTests.cs
- [ ] T010 Implement src/AgentTeam.Storage.Sqlite/Migrations/0003_board.sql per data-model.md
- [ ] T011 Test (red): token kind round-trip and `RevokeTokensAsync(kind: board)` leaves session tokens valid, in tests/AgentTeam.Storage.Sqlite.Tests/TokenRepositoryTests.cs and the in-memory store contract tests
- [ ] T012 Implement token kind in src/AgentTeam.Core/Abstractions/IStore.cs (IAgentRepository.AddTokenAsync(kind), RevokeTokensAsync(kind?)), SqliteTeamStore repositories and src/AgentTeam.Core/Testing/InMemoryTeamStore.cs

**Board access + static page skeleton (needed by every story)**

- [ ] T013 Test (red): `POST board/access` as human → 201 with token and url `…/board/{pid}#token=…`; the token authenticates as human; as an agent → 403 `human_only`; `DELETE board/access` revokes board tokens only (human CLI token still works), in tests/AgentTeam.Server.Tests/Rest/BoardAccessEndpointTests.cs
- [ ] T014 Implement `BoardService.CreateAccessAsync/RevokeAccessAsync` (human-only check in Core) in src/AgentTeam.Core/Services/BoardService.cs, register in TeamCore, endpoints in src/AgentTeam.Server/Rest/BoardEndpoints.cs
- [ ] T015 [P] Test (red): `GET /board/{pid}` returns text/html with no project data inside; `GET /board/assets/board.js` returns text/javascript; unknown asset 404; CSP, nosniff, no-referrer, no-cache headers present ([contracts/rest-api.md](contracts/rest-api.md) "Static board"), in tests/AgentTeam.Server.Tests/Board/StaticFilesTests.cs
- [ ] T016 Implement embedded static file serving and headers in src/AgentTeam.Server/Board/BoardStaticFiles.cs; minimal src/AgentTeam.Server/Board/wwwroot/index.html, board.css, board.js (token from fragment → sessionStorage, `history.replaceState`), api.js (fetch with bearer, 401/403 → unauthorized state), sse.js (fetch-stream SSE parser with Last-Event-ID and backoff)
- [ ] T017 Test (red): Playwright fixture starts the in-process server on a free loopback port with SQLite in a temp dir, seeds a project, skips with the install hint when Chromium is missing; smoke test: opening the access url shows `conn = live` and removes the token from the address bar, in tests/AgentTeam.Board.Tests/BoardFixture.cs and SmokeTests.cs
- [ ] T018 Make T017 green (wire board.js startup: load view, open stream, connection indicator)

**Checkpoint**: protocol 1.1, contracts, storage and an authenticated empty page are in place → user stories can proceed (in parallel tracks per plan.md).

---

## Phase 3: User Story 1 — See the task board live (P1) 🎯 MVP

**Goal**: kanban of all tasks, updated live. **Independent test**: open the board, claim/move a task from the CLI, card changes column within 3 s without reload.

- [ ] T019 [P] [US1] Test (red): TaskDto carries `statusChangedAt` = time of last status change and `blockedReason` only while blocked (data-model.md Task.statusChangedAt, Task.blockedReason), in tests/AgentTeam.Core.Tests/TaskServiceTests.cs
- [ ] T020 [US1] Implement the two fields in src/AgentTeam.Core/Services/TaskService.cs / Mapping.cs (and repository read of the history needed)
- [ ] T021 [P] [US1] Test (red): `BoardService.GetViewAsync` returns all tasks with `openDependencies` (only not-done dependencies, as T-n), teams with leads, `lastEventId`; non-human caller → `human_only`, in tests/AgentTeam.Core.Tests/BoardServiceTests.cs
- [ ] T022 [US1] Implement tasks/teams part of `GetViewAsync` (single store read) in src/AgentTeam.Core/Services/BoardService.cs
- [ ] T023 [P] [US1] Contract test (red): `GET board/view` shape per data-model.md BoardView, 403 for agents, in tests/AgentTeam.Server.Tests/Rest/BoardViewEndpointTests.cs
- [ ] T024 [US1] Implement `GET board/view` in src/AgentTeam.Server/Rest/BoardEndpoints.cs
- [ ] T025 [P] [US1] CLI test (red): `team board --web` as human calls board/access, prints the url, invokes the injected browser opener; `--no-open` does not open; `--revoke` calls DELETE; as an agent exits 3 `human_only`; opener failure still prints the link, in tests/AgentTeam.Cli.Tests/BoardWebCommandTests.cs
- [ ] T026 [US1] Implement `--web/--no-open/--revoke` on `team board` in src/AgentTeam.Cli/Commands/BoardWebCommand.cs (+ TaskCommands registration), browser opener (xdg-open / wslview / cmd.exe start / open / start) in src/AgentTeam.Cli/CliEnvironment.cs and src/AgentTeam.Cli/Client/TeamApiClient.cs
- [ ] T027 [P] [US1] Browser test (red): five columns (`column-{status}`), cards with number/title/assignee/`card-age`/`card-blocked`/`card-deps` per [contracts/board-ui.md](contracts/board-ui.md); claiming a task via REST moves its card to doing within 3 s; filters team/assignee and "hide done" work, in tests/AgentTeam.Board.Tests/KanbanTests.cs
- [ ] T028 [US1] Implement kanban rendering, live task updates and filters in src/AgentTeam.Server/Board/wwwroot/kanban.js, board.js, board.css (textContent only)

**Checkpoint**: MVP — the human opens a live kanban with one command.

---

## Phase 4: User Story 2 — Who is doing what, who is asleep (P1)

**Goal**: team panel with status, current task, reservations, unread count, attention highlight. **Independent test**: one agent waiting, another with unread messages and no wait → panel shows waiting / unread + highlight.

- [ ] T029 [P] [US2] Test (red): view agents (human excluded) with `currentTasks` (assigned tasks in doing), active `reservations`, `unackedCount`, `needsAttention`/`attentionReason` = offline | unread_not_waiting (data-model.md BoardAgentDto.*); reading the view does not change any receipt (FR-027), in tests/AgentTeam.Core.Tests/BoardServiceTests.cs
- [ ] T030 [US2] Implement the agents part of `GetViewAsync` (unacked counts per agent via repository query) in src/AgentTeam.Core/Services/BoardService.cs, src/AgentTeam.Core/Abstractions/IStore.cs, Sqlite repositories, InMemoryTeamStore
- [ ] T031 [P] [US2] Storage test (red): unacked count per agent query on SQLite matches in-memory store, in tests/AgentTeam.Storage.Sqlite.Tests/MessageQueryTests.cs
- [ ] T032 [P] [US2] Browser test (red): `agent-{name}` rows with `agent-status`, current task, reservations, `agent-unread`; agent with unread and not waiting gets `attention`; status changes (wait start, claim, reservation) appear within 3 s (5 s refresh for waiting/offline), in tests/AgentTeam.Board.Tests/TeamPanelTests.cs
- [ ] T033 [US2] Implement team panel and throttled view refresh in src/AgentTeam.Server/Board/wwwroot/team.js, board.js, board.css

**Checkpoint**: the trial's failure mode (an agent not listening) is visible at a glance.

---

## Phase 5: User Story 3 — Task comments on every surface (P2)

**Goal**: comments stored, delivered as `comment` messages, listable, from REST/MCP/CLI/page. **Independent test**: human comments from CLI → assignee's wait returns; reply via MCP; both listed in order everywhere.

- [ ] T034 [P] [US3] Test (red): `CommentService.AddAsync` stores the comment (data-model.md TaskComment.body limits, TaskComment.taskId must exist → `task_not_found`), sends one `comment` message with thread `task-T-n`, ref `task:T-n`, body prefixed `[T-n title]`, to recipients per data-model.md "Comment delivery" (assignee, team lead, earlier commenters, minus author, dedup, human fallback, none when human alone), records `task.commented`; all in one write (failure stores nothing), in tests/AgentTeam.Core.Tests/CommentServiceTests.cs
- [ ] T035 [P] [US3] Test (red): `ListAsync` chronological; comments immutable (no update/delete API); accepts T-n or id, in tests/AgentTeam.Core.Tests/CommentServiceTests.cs
- [ ] T036 [US3] Implement `ICommentRepository` in src/AgentTeam.Core/Abstractions/IStore.cs, SQLite + in-memory implementations, and src/AgentTeam.Core/Services/CommentService.cs (reusing MessagingService's send path for delivery and notifier wake-up)
- [ ] T037 [P] [US3] Storage test (red): comments persist across restart and list in order, in tests/AgentTeam.Storage.Sqlite.Tests/CommentRepositoryTests.cs
- [ ] T038 [P] [US3] Contract test (red): `POST/GET tasks/{id}/comments` per [contracts/rest-api.md](contracts/rest-api.md) incl. 404 `task_not_found`, 400 empty, 413 too large, in tests/AgentTeam.Server.Tests/Rest/CommentEndpointTests.cs
- [ ] T039 [US3] Implement src/AgentTeam.Server/Rest/CommentEndpoints.cs
- [ ] T040 [P] [US3] MCP contract test (red): `add_comment`, `list_comments` schemas/descriptions and results; server instructions mention `comment`, in tests/AgentTeam.Server.Tests/Mcp/CommentToolTests.cs and ToolCatalogTests.cs
- [ ] T041 [US3] Implement src/AgentTeam.Server/Mcp/CommentTools.cs and the new rule in ServerInstructions.cs; update specs/001-team-messaging/contracts/mcp-tools.md tool count references if any
- [ ] T042 [P] [US3] CLI test (red): `team task comment T-3 "…"` prints recipients; `team task comments T-3` lists `[HH:mm] author: text`; `--json` variants, in tests/AgentTeam.Cli.Tests/TaskCommentCommandTests.cs
- [ ] T043 [US3] Implement in src/AgentTeam.Cli/Commands/TaskCommands.cs and TeamApiClient; add the "Task comments" section to src/AgentTeam.Cli/Templates/TEAM.md
- [ ] T044 [P] [US3] E2E test (red): human comments via CLI on dev-1's task while dev-1 waits → wait returns the `comment`; dev-1 replies via MCP; human receives the reply; REST, MCP and CLI list the same two comments (parity), in tests/AgentTeam.E2E.Tests/CommentScenarioTests.cs
- [ ] T045 [US3] Make T044 green (fix any surface gap)

**Checkpoint**: comments work for agents without the web page.

---

## Phase 6: User Story 4 — Live message feed (P2)

**Goal**: filterable feed, newest first, paged, live. **Independent test**: messages appear live; filter on one agent keeps only its messages including new ones.

- [ ] T046 [P] [US4] Test (red): `BoardService.QueryMessagesAsync` (data-model.md "Feed query": agent as sender or recipient, thread, type, task by ref or thread, before, limit 1–200) newest first; agents → `human_only`; no receipt changes, in tests/AgentTeam.Core.Tests/BoardServiceTests.cs
- [ ] T047 [US4] Implement the message query in IStore (`IMessageRepository.QueryAsync`), SQLite (indexed, parameterized) and in-memory stores, and BoardService
- [ ] T048 [P] [US4] Storage test (red): query filters and paging on SQLite equal in-memory results; 10,000 messages page in < 200 ms, in tests/AgentTeam.Storage.Sqlite.Tests/MessageQueryTests.cs
- [ ] T049 [P] [US4] Contract test (red): `GET messages` filters, paging, limit validation, 403 for agents, in tests/AgentTeam.Server.Tests/Rest/MessagesFeedEndpointTests.cs
- [ ] T050 [US4] Implement `GET messages` in src/AgentTeam.Server/Rest/BoardEndpoints.cs
- [ ] T051 [P] [US4] Browser test (red): feed rows `msg-{id}` newest first with sender/recipients/type/thread/text; new message appears within 3 s; filters by agent/thread/type apply to later messages; `feed-more` loads older; no duplicates after reconnect; hostile body `<img src=x onerror=…>` shown literally and not executed (SC-008), in tests/AgentTeam.Board.Tests/FeedTests.cs
- [ ] T052 [US4] Implement src/AgentTeam.Server/Board/wwwroot/feed.js (+ board.css), dedup by message id

---

## Phase 7: User Story 5 — Task detail (P3)

**Goal**: drawer with description, dependencies, history, related messages, comments and comment form. **Independent test**: a task taken through several statuses with comments and a referencing handoff shows everything ordered.

- [ ] T053 [P] [US5] Browser test (red): clicking `card-{T-n}` opens `task-detail` with `task-history` (status/by/at/reason), `task-messages` (via `GET messages?task=`), `task-comments`; sending `comment-input` adds the comment and delivers it (agent inbox via REST); server error shown in `comment-error`; new comments arrive live, in tests/AgentTeam.Board.Tests/TaskDetailTests.cs
- [ ] T054 [US5] Implement src/AgentTeam.Server/Board/wwwroot/detail.js (+ board.css)

---

## Phase 8: Polish & cross-cutting

- [ ] T055 [P] Browser test (red): server restart while the page is open → `conn = reconnecting`, then `live` within 10 s with no missing/duplicated items; revoked link → `conn = unauthorized` with the CLI hint (FR-025, SC-006, board-ui.md Behaviour), in tests/AgentTeam.Board.Tests/ResilienceTests.cs
- [ ] T056 Make T055 green in sse.js / api.js / board.js
- [ ] T057 [P] Load test: 500 tasks, 20 agents, 10,000 messages → board view < 1 s server side and page ready < 3 s (SC-007), in tests/AgentTeam.Board.Tests/LoadTests.cs and tests/AgentTeam.E2E.Tests/BoardLoadTests.cs
- [ ] T058 [P] Parity test additions for comments (REST ↔ MCP ↔ CLI) in tests/AgentTeam.E2E.Tests/ParityTests.cs
- [ ] T059 [P] Docs: README (board section, `team board --web`, comments), ROADMAP (002 done; next: web write actions, self-contained binaries), specs/001-team-messaging/contracts/{rest-api,cli,mcp-tools}.md cross-links to 002 contracts
- [ ] T060 Run ./scripts/check.sh --browser (all green) and the manual [quickstart.md](quickstart.md) walk-through; record results here

---

## Dependencies & execution order

- Phase 1 → Phase 2 (T004–T018) → user stories.
- US1 (T019–T028) needs Phase 2. US2 needs `GetViewAsync` from US1 (T022) — run after US1 or in
  the same track. US3 (comments) depends only on Phase 2 and can run in parallel with US1/US2.
  US4 depends on Phase 2 (its `task` filter uses the comment thread naming from data-model.md, not
  US3 code). US5 needs US3 (comments) and US4 (`messages?task=`).
- Polish after the stories it covers.

```
Setup → Foundational ─┬─ US1 → US2 ─┐
                      ├─ US3 ───────┼─ US5 → Polish
                      └─ US4 ───────┘
```

## Parallel tracks (worktrees, as in 001)

After T018 is merged on `002-web-board`:
- **Track A – Core/Server**: T019–T024, T029–T031, T034–T041, T046–T050.
- **Track B – CLI**: T025–T026, T042–T043 (against the REST contract; uses the in-process server).
- **Track C – Page**: T027–T028, T032–T033, T051–T054 (against REST; browser tests).
Then E2E/parity/polish: T044–T045, T055–T060.

Examples of [P] tasks that can start together: T019, T021, T023, T025, T027 (US1 tests); T034,
T035, T037, T038, T040, T042 (US3 tests).

## Implementation strategy

1. MVP = Phases 1–3 (US1): a live kanban opened with one command. Demo on the Biblioteca project.
2. Add US2 (team panel) — the main pain from the trial.
3. Add US3 (comments) — agents benefit even without the page.
4. Add US4, US5, then polish (resilience, load, docs).
Every step keeps `./scripts/check.sh` green and is committed red → green → refactor.
