# Tasks: Board v2 (007)

**Input**: spec.md, plan.md, research.md (R1–R12), data-model.md, contracts/ (rest-api.md, cli.md, board-ui.md), quickstart.md
**Tests**: required (constitution IV, strict TDD): every implementation task follows its failing test task.
**Owners**: be-dev = server/core/runner, fe-dev = web (plan "Work split").
**Base**: 007 branches start from feat/006-us5 (006 complete) until 006 is merged, then rebase on main.

Format: `- [ ] T### [P?] [US?] description with path`

## Phase 1: Setup (be-dev)

- [x] T001 *(as built: DTOs `BoardAccessRequest`, `OpenQuestionKind/Dto/sDto`, `RunnerLog*` (kinds cli/runner/gap, `RunnerLogLineDto.Seq` unused in uploads), `ExpiryNotice` shared with `team permit`; routes `QuestionsOpen`, `QuestionAnswer`, `RunnerLog`, `RunnerTurns`; `forbidden_origin` already existed; schema 1.2 + `expiresAt`; tests in `tests/AgentTeam.Core.Tests/Contracts/Protocol12ContractTests.cs` + `ProtocolTests`)* Protocol 1.2 DTOs: `Protocol.Version = "1.2"` in `src/AgentTeam.Contracts/Enums.cs`; `MessageDto.ExpiresAt` and `SendMessageRequest.ExpiresAt` in `src/AgentTeam.Contracts/Dtos/Messages.cs` (data-model.md Message.expiresAt); `OpenQuestionDto`, answer fields of the board access request/response in `src/AgentTeam.Contracts/Dtos/Board.cs`; new `src/AgentTeam.Contracts/Dtos/RunnerLog.cs` (RunnerLogUploadRequest, RunnerLogLineDto, RunnerTurnDto); error codes `already_answered`, `question_expired`, `forbidden_origin` in `src/AgentTeam.Contracts/Errors.cs`; routes in `src/AgentTeam.Contracts/Routes.cs`
- [x] T002 *(as built: tests in `tests/AgentTeam.Storage.Sqlite.Tests/MigrationsTests.cs`; `ix_messages_reply_to` already existed since 0001, so none added; runner tables cascade with the agent; `cost_usd` stored as text)* Migration test then `src/AgentTeam.Storage.Sqlite/Migrations/0004_board_v2.sql`: `messages.expires_at`, `ix_messages_reply_to`, `agent_tokens.expires_at`, tables `runner_log_lines`, `runner_turns` (data-model.md RunnerLogLine.*, RunnerTurn.*); test in `tests/AgentTeam.Storage.Tests/MigrationTests.cs` (upgrade from 0003 keeps data)

## Phase 2: Foundational (be-dev)

- [x] T003 [P] *(as built: in the shared `StoreContractTests` so the in-memory and SQLite stores both run them, not a separate `OpenQuestionsTests.cs`)* Tests: messages store `expiresAt` round-trip and `OpenQuestionsToHumanAsync` (open / answered by human / expiry notice / expiresAt passed / answer from an agent does not close) in `tests/AgentTeam.Storage.Tests/OpenQuestionsTests.cs`
- [x] T004 *(as built: `IMessageRepository.OpenQuestionsToHumanAsync(projectId, now)`, `Message.ExpiresAt`; a question is closed by an `answer` from `human` or the asker's `ExpiryNotice` status replying to it)* Implement in `src/AgentTeam.Storage.Sqlite/Repositories/` (messages repository) and the store interface in `src/AgentTeam.Core/Abstractions/` (T003)
- [x] T005 [P] *(as built: `MessageRules.ValidateExpiresAt`, called from `MessagingService.SendAsync`; tests in `tests/AgentTeam.Core.Tests/MessagingExpiresAtTests.cs`)* Tests: `expiresAt` accepted only on `question`, must be after now (`validation_error` otherwise) through `MessagingService` in `tests/AgentTeam.Core.Tests/MessagingExpiresAtTests.cs`; implement in `src/AgentTeam.Core/Services/MessagingService.cs` + `MessageRules.cs`

**Checkpoint**: storage and messages carry expiry; open questions queryable.

## Phase 3: US2 — Navigation and focused views (P2, fe-dev, starts at once)

Independent test: every view from the menu, reload, back/forward, live questions count (quickstart Q9).

- [x] T006 [P] [US2] Playwright tests `tests/AgentTeam.Board.Tests/NavigationTests.cs`: menu items and `aria-current`, each route renders its view, reload keeps the view, back/forward, unknown sub-path → overview, no token in address, switcher keeps the view (contracts/board-ui.md Menu, Routes)
- [x] T007 [US2] Server route fallback: `/board/{pid}/{view}` and `/board/{pid}/agents/{name}` serve `index.html` in `src/AgentTeam.Server/Board/BoardStaticFiles.cs` (+ test in `tests/AgentTeam.Server.Tests/BoardStaticFilesTests.cs`)
- [x] T008 [US2] `src/AgentTeam.Server/Board/wwwroot/router.js` (pathname → view, pushState, popstate) and menu in `index.html`/`board.css`; `board.js` mounts views: overview (today), kanban (kanban.js + detail.js), feed full height (feed.js), agents list (team.js data, new `agents.js`) (T006)
- [x] T009 [US2] Questions count in the menu (`nav-questions-count`) from `GET /questions/open` + live updates (`message.sent` question to human, `question.closed`); until T013 lands, test with the endpoint stubbed in the fixture

> **US2 as built (fe-dev, feat/007-web):** one page, sections shown or hidden by `router.js` (`board.js` `VISIBLE` table); overview keeps the 002 layout and address. The server serves `index.html` for every `/board/{pid}/{**view}` (one catch-all; the page decides, unknown → overview and the address is made canonical). Tests for T007 are in the existing `tests/AgentTeam.Server.Tests/Board/StaticFilesTests.cs`. The team panel list is now `team-agents` so `agents` is the Agents view (contract); in the feed view the feed section's testid is `feed-full`, elsewhere `feed`. An agent that does not exist in the project falls back to the Agents list (also after a switcher change). T009: the count refreshes from `GET /questions/open` at load, every 5 s and (throttled 1 s) after any `message.*`/`question.*` event.
> **UI for US1 and US3 as built (T017, T018, T025, T026, fe-dev):** written against the contracts with Playwright route stubs until T-33 landed; live runner lines/turns are republished as `board:event` from the page's own `include=runner&agent=` stream, closed on leaving the view. The answer token is kept in `sessionStorage` as `agent-team.answer-token.{pid}` (only for the project of the link) and dropped when the server refuses it. Countdown format `1m 29s` under 10 min. Integration (be-dev, feat/007-integration) is described in the note below.
> **Integration (be-dev, feat/007-integration):** `feat/007-web` merged onto the backend. New `tests/AgentTeam.Board.Tests/RealServerTests.cs` runs the UI against the real server with no stubs: real answer link (Yes/No/text, at-most-once, revoked link → read-only, link without answer token → command only), `question.closed` across two pages (replaces the skipped test), expiry sweep, a stale row answered elsewhere (409 `already_answered` shown), duplicate events, uploaded runner lines/turns shown and live via `include=runner`, gap row, no-runner note, server restart. The stub tests (`QuestionStub`, `RunnerLogStub`) stay for what a real server cannot produce on demand (refusal codes, hostile text, delayed answers, injected events). Mismatch fixed: the server's error body is `{code, message, details}`, so `questions.js` reads `answeredBy` from `details.details` (the UI's `ApiError.details` is the whole body). The server's gap text is "N lines dropped by the runner". Everything else the UI guessed matched (`EventDto.data` payloads, `runnerStartedAt`, 401 for a refused answer link, 409 codes); the UI already refreshes the list from `GET /questions/open` on any `question.*` event, so duplicate `question.closed` are harmless.
> **pr-reviewer round 1 (be-dev):** (1) a permission shows separate `team answer <id> yes` / `no` commands with their own Copy buttons (never `yes|no`); (2) a fresh link drops the answer tokens the tab kept, only a fragment-less reload keeps them; (3) a permission past its `expiresAt` leaves the list and the count on the page itself (and a refresh that still lists it does not bring it back); (4) `RunnerLogService.UploadAsync` refuses the human; (5) the uploader drops the OLDEST waiting lines (R7), keeps the batch in flight as is and puts the gap after it, before the recent lines.

## Phase 4: US1 — Answer open questions from the web (P1)

Independent test: quickstart Q1–Q8.

### Backend (be-dev)

- [x] T010 [P] [US1] *(as built: `tests/AgentTeam.Server.Tests/Rest/AnswerTokenTests.cs`; wrong-audience answers use `human_only` 403 since there is no generic `forbidden` code; answer link on other endpoints = 401 `unauthorized`)* Tests: answer token create (default 8 h, 1–168, human only), expiry refused + purged, revoke with board access, answer token refused on every other endpoint, board token refused on answer, agent token never gets one, Origin check (`forbidden_origin`), question must be addressed to human — `tests/AgentTeam.Server.Tests/AnswerTokenTests.cs` (contracts/rest-api.md Board access, Answer; data-model.md Token.kind, Token.expires_at)
- [x] T011 [US1] *(as built: `TokenMatch.ExpiresAt`, `RemoveExpiredTokensAsync`; expired token refused and purged in `ResolveCallerAsync`; Origin must be present and equal, JSON content type; the answer body is read in the handler so the 403 comes before any 415)* Implement: `TokenKind.Answer` in `src/AgentTeam.Core/Domain/Models.cs`; `WebBoardService.CreateAccessAsync` answer option + revoke both in `src/AgentTeam.Core/Services/WebBoardService.cs`; `AllowAnswerToken` metadata + Origin/content-type checks in `src/AgentTeam.Server/Auth/AgentAuthFilter.cs`; endpoint wiring in `src/AgentTeam.Server/Rest/BoardEndpoints.cs` and the answer endpoint (T010)
- [x] T012 [P] [US1] *(as built: the rule lives in `MessagingService.InsertAsync` (same write as the insert) so REST answer, plain send of an answer, MCP and CLI all obey; the human cannot answer over MCP, so `McpAnswerOnceTests` checks the agent-side behaviour; messages: "question <id> was already answered by human at <time>." / "question <id> expired at <time> (permission denied).")* Tests: at most once and expiry for human answers to human questions on every surface (REST, MCP `answer`, CLI) incl. two concurrent answers → exactly one — `tests/AgentTeam.Core.Tests/AnswerOnceTests.cs` + `tests/AgentTeam.Server.Tests/McpAnswerOnceTests.cs`; implement in `src/AgentTeam.Core/Services/QuestionService.cs` in one store transaction (research R6)
- [x] T013 [US1] *(as built: `GET /questions/open` in `BoardEndpoints.cs`; `question.closed` data `{questionId,state}` recorded in the answering write, sweep announces expired once via `IMessageRepository.ExpiredQuestionsToAnnounceAsync`; a late expiry notice after a sweep can emit a second `expired` event, boards must be idempotent)* Tests then `GET /questions/open` (Human, Board) in `src/AgentTeam.Server/Rest/BoardEndpoints.cs`; `question.closed` event on answer/expiry notice and a 10 s expiry sweep (`src/AgentTeam.Server/QuestionExpirySweep.cs`, hosted, uses TimeProvider) — tests in `tests/AgentTeam.Server.Tests/OpenQuestionsEndpointTests.cs`
- [x] T014 [P] [US1] *(as built: tests in `PermitDecisionTests`; test fake clocks now start at real now because the test server refuses a past expiresAt)* Tests then `team permit` sends `expiresAt` = now + `permissionTimeoutMinutes` (dropped against a 1.1 server) in `src/AgentTeam.Cli/Runner/Permit/` — tests in `tests/AgentTeam.Cli.Tests/Runner/PermitExpiresAtTests.cs`
- [x] T015 [P] [US1] *(as built: tests in `tests/AgentTeam.Cli.Tests/BoardWebAnswerTests.cs`; revoke prints one line for board and answer links, no per-kind counts because DELETE stays 204)* Tests then `team board --web --answer [--answer-hours N]`, revoke counts, `team answer` errors text (contracts/cli.md) in `src/AgentTeam.Cli/Commands/BoardWebCommand.cs` and the answer command — tests in `tests/AgentTeam.Cli.Tests/Commands/BoardWebAnswerTests.cs`
- [x] T016 [US1] *(as built: real server + REST with a question shaped like permit's, not a runner process)* E2E: runner permit question answered through the REST answer endpoint with an answer token → tool allowed; second answer refused; expiry closes it — `tests/AgentTeam.E2E.Tests/AnswerFromWebScenarioTests.cs`

### UI (fe-dev)

- [x] T017 [P] [US1] Playwright `tests/AgentTeam.Board.Tests/QuestionsViewTests.cs`: rows and fields, countdown, read-only mode with `q-command`/`q-copy`/banner, Yes/No/text answers, errors (`already_answered`, `question_expired`, unauthorized), live disappearance on `question.closed` across two pages, hostile text (contracts/board-ui.md Questions view)
- [x] T018 [US1] `src/AgentTeam.Server/Board/wwwroot/questions.js` + `api.js` (answer call with answer token, JSON, bearer) + fragment/sessionStorage handling of `answer` in `board.js` (research R2) (T017)

**Checkpoint**: US1 complete — MVP (P1).

## Phase 5: US3 — Agent view with live runner log (P2)

Independent test: quickstart Q10–Q13.

### Backend (be-dev)

- [x] T019 [US3] *(already on the base: `RunnerEventText` from T-17 holds the readable-line logic; the uploader uses it)* Extract the readable-line function from `src/AgentTeam.Cli/Commands/LogsCommand.cs` into `src/AgentTeam.Cli/Runner/RunnerLogText.cs` (no behaviour change; existing LogsCommand tests stay green)
- [x] T020 [P] [US3] *(as built: `tests/AgentTeam.Server.Tests/Rest/RunnerLogEndpointTests.cs` + runner log cases in the shared `StoreContractTests`; new error code `forbidden` (403))* Tests: runner-log POST (only the agent itself; ≤200 lines; 4000-char cut; gap rows; 2000 cap; 50 turns), GET with `after`/`limit` and `hasRunner` (Human, Board, self; other agents 403), transient `runner.log`/`runner.turn` only with `include=runner` — `tests/AgentTeam.Server.Tests/RunnerLogEndpointTests.cs` (data-model.md RunnerLogLine.*, RunnerTurn.*)
- [x] T021 [US3] *(as built: `IRunnerLogRepository` (SQLite + in-memory), `EventService.PublishTransient`, `EventFilter.IncludeRunner`; rows go with the agent through the FK cascade; transient events are sent without an SSE id)* Implement `src/AgentTeam.Core/Services/RunnerLogService.cs`, store repositories, `src/AgentTeam.Server/Rest/RunnerLogEndpoints.cs`, `include=runner` in `src/AgentTeam.Server/Rest/EventsEndpoints.cs` + `src/AgentTeam.Core/Services/EventStream.cs`; delete with the agent (T020)
- [x] T022 [P] [US3] Tests: uploader batching (≤200 / 500 ms), bounded queue 1000 with gap, backoff on failure, 404 → disabled + runner log entry, never blocks (turn finishes while server is down) — `tests/AgentTeam.Cli.Tests/Runner/RunnerLogUploaderTests.cs` with a fake clock and fake client
- [x] T023 [US3] Implement `src/AgentTeam.Cli/Runner/RunnerLogUploader.cs` and hook it in `src/AgentTeam.Cli/Runner/RunnerLoop.cs` (each appended entry + turn start/end) (T022)
- [x] T024 [US3] E2E: FakeCli runner turn → lines readable via GET equal to `team logs` text; server restart mid-turn → turn unaffected, lines arrive later — `tests/AgentTeam.E2E.Tests/RunnerLogUploadScenarioTests.cs`
  - As built (T022–T024): `RunnerFiles.LogObserver` is called after each appended entry; `RunnerLoop.RunLockedAsync` runs the uploader beside the loop (background task, 2 s best-effort flush at the end, skipped when the last send failed or the server has no endpoint). `turn_end` log entries carry `costUsd`. `PermitQaTests` fake clock now starts at `UtcNow` (the server refuses a question that expires in the past). The E2E compares the uploaded lines of the turn with `team logs`; pre-turn lines are on the board only.

### UI (fe-dev)

- [x] T025 [P] [US3] Playwright `tests/AgentTeam.Board.Tests/AgentViewTests.cs`: header, questions section answerable, turns, live log with auto-scroll/hold, gap rows, `av-log-none`, commands with copy, escaped hostile lines, agents list rows (contracts/board-ui.md Agents view, Agent view)
- [x] T026 [US3] `src/AgentTeam.Server/Board/wwwroot/agentview.js` (+ `agents.js` details, `sse.js` `include=runner&agent=` stream on enter/leave) (T025)

## Phase 6: Polish

- [ ] T027 [P] Docs: README board section (menu, answer link, security notes: link audience sees logs; revoke), `docs/` protocol 1.2 notes, ROADMAP
- [ ] T028 [P] Security pass against quickstart Q7 + SC-003 list; hostile corpus over all new views
- [ ] T029 Quickstart Q1–Q15 walkthrough (human, manual part Q15 on a phone)

## Dependencies

- Setup T001–T002 → Foundational T003–T005 → US1 backend, US3 backend.
- US2 (T006–T009) depends only on the existing board; T009 needs T013 for real data.
- US1 UI T017–T018 needs T011/T013 for E2E-level browser tests; can start against stubs.
- US3 UI T025–T026 needs T021 for real data.
- 006 US5 (feat/006-us5) is the base.

## Parallel examples

- be-dev T001–T005 while fe-dev T006–T008.
- be-dev T010/T012/T014/T015 tests in parallel files; fe-dev T017 meanwhile.
- be-dev T019–T024 while fe-dev T018 then T025.

## Implementation strategy

MVP = Setup + Foundational + US1 (backend + UI) + US2 menu basics. Then US3. Each phase ends with
`./scripts/check.sh --browser` green, commit and handoff to architect (tester verdict per phase).
