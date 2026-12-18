# Implementation Plan: Board v2 — navigation, questions answered from the web, agent view with live log

**Branch**: `feat/007-board-v2` | **Date**: 2026-12-18 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `specs/007-board-v2/spec.md`

## Summary

Extend the 002 web board with a menu and focused views (Overview, Kanban, Questions, Agents, agent
view, Feed), let the human answer open questions and permission requests from the page with a
separate, expiring, revocable **answer token**, and show each runner's **live readable log** and
last turns in the agent view. Server side: answer token kind, open-questions query, at-most-once
answers, protocol 1.2 `expiresAt` on questions (set by `team permit`), runner log upload endpoint
with bounded storage and transient SSE events. Runner side: an uploader that never blocks turns.
Web side: plain-JS routing and views, no build. Decisions in [research.md](research.md).

## Technical Context

**Language/Version**: C# / .NET 11 (server, core, CLI, runner); plain HTML+JS+CSS for the board (no build)

**Primary Dependencies**: existing only — ASP.NET Core minimal APIs, SQLite (Microsoft.Data.Sqlite), System.CommandLine, Playwright for .NET (tests)

**Storage**: SQLite, migration `0004_board_v2.sql` (messages.expires_at, agent_tokens.expires_at, runner_log_lines, runner_turns, reply_to index)

**Testing**: xUnit (Core, Storage, Server, Cli), E2E (real server + FakeCli runners), Playwright (Board.Tests); strict TDD

**Target Platform**: Linux, macOS, Windows (same as today); board in current desktop and mobile browsers

**Project Type**: web service + CLI + embedded web UI (existing solution layout)

**Performance Goals**: question closed/answered visible on all pages ≤2 s; log lines visible ≤2 s; upload never adds latency to a turn

**Constraints**: local-first; tokens never in addresses; bounded storage (2000 lines / 50 turns per agent); protocol change additive only (1.2)

**Scale/Scope**: ≤20 agents per project, a few browsers; bursts of hundreds of log lines per second per agent

## Constitution Check

| Principle | Check | Status |
|---|---|---|
| I Protocol-First | `expiresAt`, open questions, answer token, runner-log endpoints and SSE kinds written in contracts/rest-api.md before code; protocol 1.2 additive | PASS |
| II One Core, thin adapters | open-question logic, at-most-once rule and log storage in Core/Storage; REST/MCP/CLI/web call the same operations (answer = `QuestionService.AnswerAsync`) | PASS |
| III Agent-Agnostic | runner uploader is CLI-independent (uses readable lines from the adapters' `Describe`) | PASS |
| IV TDD + contract tests | every task starts with failing tests; security tests for token/origin rules (SC-003) | PASS |
| V Local-First, Simplicity | no new dependencies, no framework, no new process; reuse token table and SSE | PASS |
| VI Durability, Observability | answers and `question.closed` persisted as events; log lines bounded and transient on SSE; runner records upload state in its local log | PASS |
| VII Human in Command | only `human` answers (answer token is human-only, agents refused); at-most-once and expiry enforced server-side; read-only link still shows the terminal command | PASS |

Post-design re-check: PASS (no violations, Complexity Tracking empty).

## Project Structure

### Documentation (this feature)

```text
specs/007-board-v2/
├── plan.md  research.md  data-model.md  quickstart.md
├── contracts/ (rest-api.md, cli.md, board-ui.md)
└── tasks.md   (/speckit-tasks)
```

### Source Code (repository root)

```text
src/AgentTeam.Contracts/      Enums.cs (Version 1.2), Dtos/Messages.cs (ExpiresAt), Dtos/Board.cs (answer token, OpenQuestionDto),
                              Dtos/RunnerLog.cs (new), Errors.cs (already_answered, question_expired, forbidden_origin), Routes.cs
src/AgentTeam.Core/           Domain/Models.cs (TokenKind.Answer), Services/QuestionService.cs (once/expired, OpenQuestions),
                              Services/WebBoardService.cs (answer token), Services/RunnerLogService.cs (new), Services/EventStream.cs (transient kinds),
                              Abstractions (store interfaces)
src/AgentTeam.Storage.Sqlite/ Migrations/0004_board_v2.sql, Repositories (messages open-question query, runner log/turns)
src/AgentTeam.Server/         Auth/AgentAuthFilter.cs (AllowAnswerToken, Origin check), Rest/BoardEndpoints.cs, Rest/RunnerLogEndpoints.cs (new),
                              Rest/EventsEndpoints.cs (include=runner), Board/BoardStaticFiles.cs (route fallback), QuestionExpirySweep (hosted)
src/AgentTeam.Server/Board/wwwroot/  router.js, questions.js, agents.js, agentview.js (new); board.js, index.html, board.css, api.js, sse.js (changed)
src/AgentTeam.Cli/            Commands/BoardWebCommand.cs (--answer), Runner/RunnerLogUploader.cs (new), Runner/RunnerLogText.cs (extracted from LogsCommand),
                              Runner/RunnerLoop.cs (hook), Runner/Permit (expiresAt)
tests/                        Core.Tests, Storage.Tests, Server.Tests, Cli.Tests, E2E.Tests, Board.Tests (Playwright)
```

**Structure Decision**: existing solution layout; no new projects.

## Work split and order

- **be-dev** (server/core/runner): Setup (contracts DTOs, migration) → US1 backend (answer token,
  open questions, once/expiry, permit `expiresAt`, `question.closed`, CLI `--answer`) → US3 backend
  (log text extraction, uploader, endpoints, storage, SSE). 
- **fe-dev** (web): US2 (menu, router, views from existing parts) at once → US1 UI → US3 UI, each
  against the contracts; Playwright tests use the Board.Tests server fixture once be-dev's endpoints
  land (until then, tests for those views stay red/skipped per task).
- Dependency: 006 US5 switcher (feat/006-us5) must be merged first or 007 rebased onto it; fe-dev
  starts US2 on top of feat/006-us5.

## Complexity Tracking

None.
