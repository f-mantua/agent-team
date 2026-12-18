# Tasks: Board v2 (007)

**Input**: spec.md, plan.md, research.md (R1–R12), data-model.md, contracts/ (rest-api.md, cli.md, board-ui.md), quickstart.md
**Tests**: required (constitution IV, strict TDD): every implementation task follows its failing test task.
**Owners**: be-dev = server/core/runner, fe-dev = web (plan "Work split").
**Base**: 007 branches start from feat/006-us5 (006 complete) until 006 is merged, then rebase on main.

Format: `- [ ] T### [P?] [US?] description with path`

## Phase 1: Setup (be-dev)

- [ ] T001 Protocol 1.2 DTOs: `Protocol.Version = "1.2"` in `src/AgentTeam.Contracts/Enums.cs`; `MessageDto.ExpiresAt` and `SendMessageRequest.ExpiresAt` in `src/AgentTeam.Contracts/Dtos/Messages.cs` (data-model.md Message.expiresAt); `OpenQuestionDto`, answer fields of the board access request/response in `src/AgentTeam.Contracts/Dtos/Board.cs`; new `src/AgentTeam.Contracts/Dtos/RunnerLog.cs` (RunnerLogUploadRequest, RunnerLogLineDto, RunnerTurnDto); error codes `already_answered`, `question_expired`, `forbidden_origin` in `src/AgentTeam.Contracts/Errors.cs`; routes in `src/AgentTeam.Contracts/Routes.cs`
- [ ] T002 Migration test then `src/AgentTeam.Storage.Sqlite/Migrations/0004_board_v2.sql`: `messages.expires_at`, `ix_messages_reply_to`, `agent_tokens.expires_at`, tables `runner_log_lines`, `runner_turns` (data-model.md RunnerLogLine.*, RunnerTurn.*); test in `tests/AgentTeam.Storage.Tests/MigrationTests.cs` (upgrade from 0003 keeps data)

## Phase 2: Foundational (be-dev)

- [ ] T003 [P] Tests: messages store `expiresAt` round-trip and `OpenQuestionsToHumanAsync` (open / answered by human / expiry notice / expiresAt passed / answer from an agent does not close) in `tests/AgentTeam.Storage.Tests/OpenQuestionsTests.cs`
- [ ] T004 Implement in `src/AgentTeam.Storage.Sqlite/Repositories/` (messages repository) and the store interface in `src/AgentTeam.Core/Abstractions/` (T003)
- [ ] T005 [P] Tests: `expiresAt` accepted only on `question`, must be after now (`validation_error` otherwise) through `MessagingService` in `tests/AgentTeam.Core.Tests/MessagingExpiresAtTests.cs`; implement in `src/AgentTeam.Core/Services/MessagingService.cs` + `MessageRules.cs`

**Checkpoint**: storage and messages carry expiry; open questions queryable.

## Phase 3: US2 — Navigation and focused views (P2, fe-dev, starts at once)

Independent test: every view from the menu, reload, back/forward, live questions count (quickstart Q9).

- [x] T006 [P] [US2] Playwright tests `tests/AgentTeam.Board.Tests/NavigationTests.cs`: menu items and `aria-current`, each route renders its view, reload keeps the view, back/forward, unknown sub-path → overview, no token in address, switcher keeps the view (contracts/board-ui.md Menu, Routes)
- [x] T007 [US2] Server route fallback: `/board/{pid}/{view}` and `/board/{pid}/agents/{name}` serve `index.html` in `src/AgentTeam.Server/Board/BoardStaticFiles.cs` (+ test in `tests/AgentTeam.Server.Tests/BoardStaticFilesTests.cs`)
- [x] T008 [US2] `src/AgentTeam.Server/Board/wwwroot/router.js` (pathname → view, pushState, popstate) and menu in `index.html`/`board.css`; `board.js` mounts views: overview (today), kanban (kanban.js + detail.js), feed full height (feed.js), agents list (team.js data, new `agents.js`) (T006)
- [x] T009 [US2] Questions count in the menu (`nav-questions-count`) from `GET /questions/open` + live updates (`message.sent` question to human, `question.closed`); until T013 lands, test with the endpoint stubbed in the fixture

> **US2 as built (fe-dev, feat/007-web):** one page, sections shown or hidden by `router.js` (`board.js` `VISIBLE` table); overview keeps the 002 layout and address. The server serves `index.html` for every `/board/{pid}/{**view}` (one catch-all; the page decides, unknown → overview and the address is made canonical). Tests for T007 are in the existing `tests/AgentTeam.Server.Tests/Board/StaticFilesTests.cs`. The team panel list is now `team-agents` so `agents` is the Agents view (contract); in the feed view the feed section's testid is `feed-full`, elsewhere `feed`. The agent view (`/agents/{name}`) was the header only at this point (completed by T026, see the next note); an agent that does not exist in the project falls back to the Agents list (also after a switcher change). T009: the count refreshes from `GET /questions/open` at load, every 5 s and (throttled 1 s) after any `message.*`/`question.*` event; the browser test stubs the endpoint with `page.RouteAsync` until T-33 lands.
> **UI for US1 and US3 as built (T017, T018, T025, T026), written against the contracts with stubs:** `GET /questions/open`, the answer endpoint and the runner-log/turns endpoints are Playwright route stubs (`tests/AgentTeam.Board.Tests/QuestionStub.cs`, `RunnerLogStub.cs`) until be-dev's T-33 lands; live runner lines/turns are injected as `board:event` (the page republishes `runner.*` events from its own `include=runner&agent=` stream, closed on leaving the view). One test is skipped, waiting for T-33: an answer in one page closes the question in another via the server's `question.closed`. What to switch on after the merge: real E2E of Q1-Q8/Q10 (T016/T024) and a look at the guesses below.
> Guesses to check against be-dev's code: the `runner.log`/`runner.turn`/`question.closed` payload is in `EventDto.data` (`{agent, lines}`, `{agent, turn}`, `{questionId, state}`); `runner-log` lines come with `seq`/`at`/`turn`/`kind`/`text` and `hasRunner`; `runner-turns` → `{turns:[{turn, runnerStartedAt, startedAt, endedAt, outcome, exitCode, costUsd}]}`; an expired/revoked answer token is `401` (or `403` that is not `forbidden_origin`/`forbidden`), `409 already_answered`/`question_expired` carry `code` (and `answeredBy` when known).
> Testids added to the contract: `questions-list`, `av-turn-rows`, `av-turn-{n}`, `av-log-lines`, `av-log-line`, `av-log-latest`, `av-cmd-{logs|attach|restart}`, `av-copy-{…}`, `av-message-rows`, `av-questions-empty`; agents view rows `agent-row-{name}` with `agent-row-{name|status|task|unread|questions|runner}`. Countdown format `1m 29s` under 10 min. The answer token is kept in `sessionStorage` as `agent-team.answer-token.{pid}` (only for the project of the link) and dropped when the server refuses it.

## Phase 4: US1 — Answer open questions from the web (P1)

Independent test: quickstart Q1–Q8.

### Backend (be-dev)

- [ ] T010 [P] [US1] Tests: answer token create (default 8 h, 1–168, human only), expiry refused + purged, revoke with board access, answer token refused on every other endpoint, board token refused on answer, agent token never gets one, Origin check (`forbidden_origin`), question must be addressed to human — `tests/AgentTeam.Server.Tests/AnswerTokenTests.cs` (contracts/rest-api.md Board access, Answer; data-model.md Token.kind, Token.expires_at)
- [ ] T011 [US1] Implement: `TokenKind.Answer` in `src/AgentTeam.Core/Domain/Models.cs`; `WebBoardService.CreateAccessAsync` answer option + revoke both in `src/AgentTeam.Core/Services/WebBoardService.cs`; `AllowAnswerToken` metadata + Origin/content-type checks in `src/AgentTeam.Server/Auth/AgentAuthFilter.cs`; endpoint wiring in `src/AgentTeam.Server/Rest/BoardEndpoints.cs` and the answer endpoint (T010)
- [ ] T012 [P] [US1] Tests: at most once and expiry for human answers to human questions on every surface (REST, MCP `answer`, CLI) incl. two concurrent answers → exactly one — `tests/AgentTeam.Core.Tests/AnswerOnceTests.cs` + `tests/AgentTeam.Server.Tests/McpAnswerOnceTests.cs`; implement in `src/AgentTeam.Core/Services/QuestionService.cs` in one store transaction (research R6)
- [ ] T013 [US1] Tests then `GET /questions/open` (Human, Board) in `src/AgentTeam.Server/Rest/BoardEndpoints.cs`; `question.closed` event on answer/expiry notice and a 10 s expiry sweep (`src/AgentTeam.Server/QuestionExpirySweep.cs`, hosted, uses TimeProvider) — tests in `tests/AgentTeam.Server.Tests/OpenQuestionsEndpointTests.cs`
- [ ] T014 [P] [US1] Tests then `team permit` sends `expiresAt` = now + `permissionTimeoutMinutes` (dropped against a 1.1 server) in `src/AgentTeam.Cli/Runner/Permit/` — tests in `tests/AgentTeam.Cli.Tests/Runner/PermitExpiresAtTests.cs`
- [ ] T015 [P] [US1] Tests then `team board --web --answer [--answer-hours N]`, revoke counts, `team answer` errors text (contracts/cli.md) in `src/AgentTeam.Cli/Commands/BoardWebCommand.cs` and the answer command — tests in `tests/AgentTeam.Cli.Tests/Commands/BoardWebAnswerTests.cs`
- [ ] T016 [US1] E2E: runner permit question answered through the REST answer endpoint with an answer token → tool allowed; second answer refused; expiry closes it — `tests/AgentTeam.E2E.Tests/AnswerFromWebScenarioTests.cs`

### UI (fe-dev)

- [x] T017 [P] [US1] Playwright `tests/AgentTeam.Board.Tests/QuestionsViewTests.cs`: rows and fields, countdown, read-only mode with `q-command`/`q-copy`/banner, Yes/No/text answers, errors (`already_answered`, `question_expired`, unauthorized), live disappearance on `question.closed` across two pages, hostile text (contracts/board-ui.md Questions view)
- [x] T018 [US1] `src/AgentTeam.Server/Board/wwwroot/questions.js` + `api.js` (answer call with answer token, JSON, bearer) + fragment/sessionStorage handling of `answer` in `board.js` (research R2) (T017)

**Checkpoint**: US1 complete — MVP (P1).

## Phase 5: US3 — Agent view with live runner log (P2)

Independent test: quickstart Q10–Q13.

### Backend (be-dev)

- [ ] T019 [US3] Extract the readable-line function from `src/AgentTeam.Cli/Commands/LogsCommand.cs` into `src/AgentTeam.Cli/Runner/RunnerLogText.cs` (no behaviour change; existing LogsCommand tests stay green)
- [ ] T020 [P] [US3] Tests: runner-log POST (only the agent itself; ≤200 lines; 4000-char cut; gap rows; 2000 cap; 50 turns), GET with `after`/`limit` and `hasRunner` (Human, Board, self; other agents 403), transient `runner.log`/`runner.turn` only with `include=runner` — `tests/AgentTeam.Server.Tests/RunnerLogEndpointTests.cs` (data-model.md RunnerLogLine.*, RunnerTurn.*)
- [ ] T021 [US3] Implement `src/AgentTeam.Core/Services/RunnerLogService.cs`, store repositories, `src/AgentTeam.Server/Rest/RunnerLogEndpoints.cs`, `include=runner` in `src/AgentTeam.Server/Rest/EventsEndpoints.cs` + `src/AgentTeam.Core/Services/EventStream.cs`; delete with the agent (T020)
- [ ] T022 [P] [US3] Tests: uploader batching (≤200 / 500 ms), bounded queue 1000 with gap, backoff on failure, 404 → disabled + runner log entry, never blocks (turn finishes while server is down) — `tests/AgentTeam.Cli.Tests/Runner/RunnerLogUploaderTests.cs` with a fake clock and fake client
- [ ] T023 [US3] Implement `src/AgentTeam.Cli/Runner/RunnerLogUploader.cs` and hook it in `src/AgentTeam.Cli/Runner/RunnerLoop.cs` (each appended entry + turn start/end) (T022)
- [ ] T024 [US3] E2E: FakeCli runner turn → lines readable via GET equal to `team logs` text; server restart mid-turn → turn unaffected, lines arrive later — `tests/AgentTeam.E2E.Tests/RunnerLogUploadScenarioTests.cs`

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
