# Implementation Plan: Web Board

**Branch**: `002-web-board` | **Date**: 2026-11-28 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `/specs/002-web-board/spec.md`

## Summary

A live web board for the human, served by `team serve` and opened with `team board --web`: kanban
of tasks, team panel that highlights agents not listening, filterable message feed and task detail.
It adds one protocol capability, **task comments** (new message type `comment`, protocol 1.1),
available from REST, MCP, CLI and the page. Technically: a `BoardService` and `CommentService` in
the Core, a migration, human-only endpoints (`board/access`, `board/view`, `messages`), static
HTML/CSS/JS embedded in the server assembly, live updates through the existing event stream read
with `fetch`, and Playwright browser tests (see [research.md](research.md)).

## Technical Context

**Language/Version**: C# / .NET 10 (server, CLI, tests); browser side: plain JavaScript ES2022
modules, HTML, CSS (no framework, no build).

**Primary Dependencies**: existing (ASP.NET Core Minimal API, ModelContextProtocol.AspNetCore
2.4.0, Microsoft.Data.Sqlite, System.CommandLine); new: `Microsoft.Extensions.FileProviders.Embedded`
(embedded static files), `Microsoft.Playwright` (tests only).

**Storage**: same SQLite instance database; migration `0003_board.sql` (`task_comments`,
`agent_tokens.kind`).

**Testing**: xUnit v3 on Microsoft Testing Platform (unit, contract, CLI, E2E as in 001); new
`tests/AgentTeam.Board.Tests` with Playwright headless Chromium, skipped when Chromium is missing.

**Target Platform**: Linux (incl. WSL), macOS, Windows; evergreen desktop browsers.

**Project Type**: existing multi-project solution (library + web service + CLI) gaining a static
web front end inside the server.

**Performance Goals**: board open < 3 s with 500 tasks / 20 agents / 10,000 messages (SC-007);
changes visible < 3 s (SC-002); recovery after restart < 10 s (SC-006).

**Constraints**: loopback only; no frontend toolchain; no data in HTML; strict CSP; reading the
board MUST NOT change receipts (FR-027); protocol change backward compatible.

**Scale/Scope**: 1 page (+ drawer), 4 new REST endpoints + 2 changed DTOs, 2 MCP tools, 3 CLI
command forms, 1 migration, ~1 new Core service pair.

## Constitution Check

*Gate before Phase 0; re-checked after Phase 1.*

| Principle | Check | Status |
|---|---|---|
| I. Protocol-First | Comments, `comment` type, `human_only`, board tokens are specified in [contracts/protocol-1.1.md](contracts/protocol-1.1.md) and applied to `docs/protocol/v1.md` as the first implementation task. MINOR bump 1.0 → 1.1, backward compatible. | ✅ |
| II. One Core, thin adapters | Recipients, needs-attention, feed filters, board view are computed in `AgentTeam.Core` (`CommentService`, `BoardService`); REST/MCP/CLI/page only map. The page renders what the view says (no domain rules in JS beyond display filtering). | ✅ |
| III. Agent-Agnostic | Comments usable via CLI and MCP; `TEAM.md` and server instructions updated. Board is human-only and does not affect agents. | ✅ |
| IV. TDD + contract tests | Every task in tasks.md is preceded by its failing test; contract tests for each new endpoint and tool; E2E for the comment scenario; browser tests for the page. | ✅ |
| V. Local-First & Simplicity | Same process, same DB, loopback, files embedded; no framework, no new runtime dependency besides an embedded file provider. | ✅ |
| VI. Durability & Observability | Comments are append-only and produce messages + `task.commented` events, visible in `team watch` and the feed. | ✅ |
| VII. Human in Command | The board is the human's view; human-only endpoints; viewing never acknowledges messages. | ✅ |
| Language rule | All code, UI text and docs in English. | ✅ |

Post-design re-check (after data-model and contracts): no violations; nothing in Complexity
Tracking.

## Project Structure

### Documentation (this feature)

```text
specs/002-web-board/
├── spec.md
├── plan.md              # this file
├── research.md          # R1–R10 decisions
├── data-model.md
├── quickstart.md
├── contracts/
│   ├── protocol-1.1.md
│   ├── rest-api.md
│   ├── mcp-tools.md
│   ├── cli.md
│   └── board-ui.md
├── checklists/requirements.md
└── tasks.md             # /speckit-tasks
```

### Source Code (repository root)

```text
docs/protocol/v1.md, message.schema.json          # protocol 1.1 first
src/AgentTeam.Contracts/
├── Enums.cs                 # MessageType.Comment, Protocol.Version = "1.1"
├── Errors.cs, ErrorCatalog.cs  # human_only
├── Routes.cs, McpToolNames  # comments, board routes, tools
└── Dtos/Board.cs, Dtos/Comments.cs, Dtos/Tasks.cs (statusChangedAt, blockedReason)
src/AgentTeam.Core/
├── Services/CommentService.cs   # add/list, recipients, message + event in one write
├── Services/BoardService.cs     # board view, feed query, board access tokens
├── Services/TaskService.cs      # DTO fields
└── Abstractions/IStore.cs       # ICommentRepository, message query, token kind
src/AgentTeam.Storage.Sqlite/
├── Migrations/0003_board.sql
└── Repositories (comments, message query, token kind)
src/AgentTeam.Server/
├── Rest/CommentEndpoints.cs, Rest/BoardEndpoints.cs
├── Mcp/CommentTools.cs, Mcp/ServerInstructions.cs
└── Board/BoardStaticFiles.cs + Board/wwwroot/{index.html, board.css, board.js, sse.js, render.js}
src/AgentTeam.Cli/
├── Commands/TaskCommands.cs (comment, comments), Commands/BoardWebCommand.cs
├── CliEnvironment.cs (browser opener)
└── Templates/TEAM.md (task comments section)
tests/
├── AgentTeam.Core.Tests/ (CommentServiceTests, BoardServiceTests)
├── AgentTeam.Storage.Sqlite.Tests/ (migration 0003, comments, query)
├── AgentTeam.Server.Tests/ (Rest/CommentEndpointTests, Rest/BoardEndpointTests, Mcp/CommentToolTests, Board/StaticFilesTests)
├── AgentTeam.Cli.Tests/ (TaskCommentCommandTests, BoardWebCommandTests)
├── AgentTeam.E2E.Tests/ (CommentScenarioTests, Parity additions)
└── AgentTeam.Board.Tests/ (new: Playwright browser tests)
scripts/check.sh (--browser)
```

**Structure Decision**: extend the existing projects (no new production project); the page lives
inside `AgentTeam.Server` as embedded resources so the global tool keeps shipping as one package.
One new test project for browser tests, isolated so that missing Chromium never breaks the rest.

## Parallelization

After the shared contracts (protocol doc, Contracts DTOs/routes/enums, migration) are committed,
three tracks can run on separate worktrees, as in 001:

1. **Core + Storage + REST + MCP** (comments, board view, feed, board access).
2. **CLI** (`task comment(s)`, `board --web`) against the REST contract.
3. **Page** (static files + Playwright tests) against the REST contract, using a server with seeded
   data.

Merge order: 1 → 2 → 3; E2E and quickstart validation last.

## Complexity Tracking

No constitution violations to justify.
