# Implementation Plan: Team Messaging v1

**Branch**: `001-team-messaging` | **Date**: 2026-11-28 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `/specs/001-team-messaging/spec.md`

## Summary

A protocol and tooling that let agents from different CLIs collaborate on the same machine. A
single .NET process (`team serve`) hosts the domain Core, a local REST API and an MCP server
(Streamable HTTP, one endpoint per project), with a single SQLite database per instance holding
multiple isolated projects. The `team` CLI (dotnet tool) is the client for the human and for
agents (above all `team wait` in the background for wake-up). `team init` connects a project:
it generates the configuration, `.mcp.json` for Copilot/Claude and `TEAM.md` with the rules for
agents. Details of the choices in [research.md](research.md).

## Technical Context

**Language/Version**: C# 14 / .NET 10 (SDK 10.0.404)

**Primary Dependencies**: ASP.NET Core 10 Minimal API, ModelContextProtocol.AspNetCore 2.4.0,
Microsoft.Data.Sqlite 10.0.15, System.CommandLine 3.0.0, Ulid 1.4.1,
Microsoft.Extensions.FileSystemGlobbing 10.0.x

**Storage**: SQLite (WAL) in `~/.agent-team/team.db`, single per instance, multi-project,
embedded SQL migrations

**Testing**: xunit.v3, Microsoft.AspNetCore.Mvc.Testing (WebApplicationFactory),
ModelContextProtocol client for the MCP tests

**Target Platform**: Linux (incl. WSL2), Windows, macOS; server on 127.0.0.1 only

**Project Type**: local service (REST + MCP) + CLI + domain library

**Performance Goals**: delivery to a waiting agent < 2 s p95 (internal target < 200 ms);
20 concurrent agents per instance

**Constraints**: no external services; `team` fails in < 3 s if the server does not respond;
no message loss on restart; body ≤ 64 KB

**Scale/Scope**: ~10 projects per instance, ~20 active agents, ~100k messages without degradation;
~24 MCP tools, ~35 REST endpoints, ~30 CLI commands

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Principle | Check | Result |
|---|---|---|
| I. Protocol-First | Envelope in `contracts/message.schema.json` with `protocolVersion`; to be copied into `docs/protocol/` as the normative spec in the Setup phase | ✅ |
| II. One Core, thin adapters | Logic in `AgentTeam.Core`; REST/MCP/CLI map DTOs ↔ services; single writer = server | ✅ |
| III. Agent-Agnostic | Every operation = CLI command + MCP tool; `team wait` without hooks; generic `TEAM.md` | ✅ |
| IV. TDD and Contract Tests | Strict TDD (red → green → refactor), Core unit tests, contract tests for every endpoint and tool, REST/MCP/CLI parity tests, e2e scenarios | ✅ |
| V. Local-First and Simplicity | Local SQLite, loopback, `local` board; GitHub only as a future provider behind `ITaskBoard` | ✅ |
| VI. Durability and Observability | Append-only messages, separate receipts, ULID, idempotency key, events table + SSE | ✅ |
| VII. Human in Command | `human` in every team, `directive` at the top of the inbox, `team watch`, interactive agent sessions | ✅ |
| Technical constraints | .NET 10, Minimal API, official MCP SDK, SQLite WAL, System.CommandLine, xUnit | ✅ |
| Development workflow | `AgentTeam.Contracts` + Core interfaces committed before parallel work (Phase A) | ✅ |

**Post-design re-check**: no violations. The CLI references the Server project only for the
`serve` command (same installable package): it introduces no logic into the CLI.

## Project Structure

### Documentation (this feature)

```text
specs/001-team-messaging/
├── plan.md
├── research.md
├── data-model.md
├── quickstart.md
├── contracts/
│   ├── message.schema.json
│   ├── rest-api.md
│   ├── mcp-tools.md
│   ├── cli.md
│   └── errors.md
└── tasks.md             # /speckit-tasks
```

### Source Code (repository root)

```text
AgentTeam.slnx
Directory.Build.props          # net10.0, Nullable, TreatWarningsAsErrors, LangVersion latest
Directory.Packages.props       # centralized versions
docs/protocol/                 # normative protocol spec (envelope, types, addresses, delivery)
src/
├── AgentTeam.Contracts/       # DTOs, enums, error codes, REST routes, MCP tool names — zero dependencies
├── AgentTeam.Core/
│   ├── Domain/                # ProjectId, Address, Message, Task, Contract, Reservation, ...
│   ├── Abstractions/          # IProjectRepository, IMessageRepository, ..., ITaskBoard,
│   │                          # IInboxNotifier, IEventSink, IClock, IIdGenerator
│   ├── Services/              # ProjectService, AgentService, MessagingService, TaskService,
│   │                          # ContractService, ReservationService, EventService
│   ├── Boards/LocalTaskBoard.cs
│   └── Testing/InMemory*      # in-memory repositories (used by tests and parallel tracks)
├── AgentTeam.Storage.Sqlite/  # SQLite repositories, embedded migrations (Migrations/0001_init.sql)
├── AgentTeam.Server/
│   ├── Program.cs / ServerHost.cs   # reusable host (also from `team serve` and tests)
│   ├── Auth/                  # bearer token → AgentContext
│   ├── Rest/                  # Minimal API endpoints per area (Projects, Agents, Messages, ...)
│   └── Mcp/                   # MCP tools per area + server instructions
└── AgentTeam.Cli/
    ├── Commands/              # System.CommandLine, one file per group
    ├── Client/TeamApiClient.cs     # HttpClient typed on the Contracts DTOs
    ├── Config/                # lookup of .team/config.json, credentials.json
    ├── Output/                # human / --json formatting
    └── Templates/TEAM.md
tests/
├── AgentTeam.Core.Tests/            # unit, with in-memory repositories
├── AgentTeam.Storage.Sqlite.Tests/  # repositories, migrations, isolation between projects
├── AgentTeam.Server.Tests/          # REST contract + MCP contract + REST/MCP parity
├── AgentTeam.Cli.Tests/             # commands against a test server, exit codes, output
└── AgentTeam.E2E.Tests/             # multi-agent US1–US8 scenarios, restart
```

**Structure Decision**: a multi-project .NET solution as above. `Contracts` and `Core` are the
common base; `Storage.Sqlite`, `Server/Rest`, `Server/Mcp`, `Cli` are independent adapters and can
be developed in parallel after Phase A.

## Work plan and parallelism

**Phase A — foundations (sequential, one session)**
1. Solution skeleton, `Directory.*.props`, local CI (`dotnet build -warnaserror && dotnet test`).
2. `docs/protocol/v1.md` from the spec + `contracts/`.
3. Complete `AgentTeam.Contracts` (DTOs, enums, errors, routes, tool names).
4. `AgentTeam.Core`: domain, interfaces, complete services with in-memory repositories and unit
   tests (this is the logic: addresses, inbox, idempotency, atomic claim, transitions, contracts,
   reservations, notifier).
5. Minimal `ServerHost` (DI + `/health`) to define where REST and MCP hook in.
Gate: Contracts and Core interfaces frozen and committed on the feature branch's `main`.

**Phase B — three tracks in parallel (separate git worktrees/branches)**

| Track | Branch | Touches only | Depends on |
|---|---|---|---|
| 🅰 Storage + REST | `001-track-api` | `Storage.Sqlite/`, `Server/Rest/`, `Server/Auth/`, related tests | Contracts, Core |
| 🅱 MCP | `001-track-mcp` | `Server/Mcp/`, MCP tests | Contracts, Core (uses in-memory repos until 🅰 is merged) |
| 🅲 CLI | `001-track-cli` | `Cli/`, CLI tests | Contracts (against REST: uses `ServerHost` with in-memory repos) |

Rules: a track does not modify `Contracts`/`Core` without notifying the others (constitution);
coordination during Phase B happens with the user's current file-based method.

**Phase C — integration (sequential)**: merge 🅰 → 🅱 → 🅲, REST/MCP/CLI parity tests, e2e
US1–US8, restart, manual quickstart with Copilot + Claude Code.

## Complexity Tracking

No constitution violations to justify.
