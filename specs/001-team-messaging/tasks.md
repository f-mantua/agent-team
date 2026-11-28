---
description: "Task list for Team Messaging v1"
---

# Tasks: Team Messaging v1

**Input**: `specs/001-team-messaging/` — plan.md, spec.md, research.md, data-model.md, contracts/, quickstart.md

**Tests**: mandatory, **strict TDD** (constitution IV). Every pair is `🔴 Test` → `🟢 Impl`:
the test is written first, run and **seen failing**, then the minimal code to make it pass is
written, then refactor. A 🟢 task is not started until its 🔴 is red.

## Format: `- [ ] ID [P?] [Story?] [Lane] Description`

- **[P]**: parallelizable (different files, no dependency on incomplete tasks)
- **[USn]**: user story from spec.md
- **Lane** (who does it, see plan.md "Work plan"):
  - **[CORE]** Phase A, single session: domain and services in `src/AgentTeam.Core`
  - **[API]** Track 🅰: `src/AgentTeam.Storage.Sqlite`, `src/AgentTeam.Server/Rest`, `Server/Auth`
  - **[MCP]** Track 🅱: `src/AgentTeam.Server/Mcp`
  - **[CLI]** Track 🅲: `src/AgentTeam.Cli`
  - **[E2E]** Phase C: `tests/AgentTeam.E2E.Tests`

Test convention: `tests/<Project>.Tests/<Area>/<Name>Tests.cs`, xunit.v3. Core services are
tested with the in-memory repositories and a `FakeClock`.

---

## Phase 1: Setup (shared infrastructure)

- [x] T001 Create `AgentTeam.slnx` with the projects `src/AgentTeam.Contracts`, `src/AgentTeam.Core`, `src/AgentTeam.Storage.Sqlite`, `src/AgentTeam.Server`, `src/AgentTeam.Cli` and the tests `tests/AgentTeam.{Core,Storage.Sqlite,Server,Cli,E2E}.Tests` with the references from plan.md
- [x] T002 [P] `Directory.Build.props`: net10.0, `Nullable` enable, `TreatWarningsAsErrors`, `LangVersion` latest, `ImplicitUsings`
- [x] T003 [P] `Directory.Packages.props` with the versions from research.md R1 (central package management)
- [x] T004 [P] `.editorconfig` + check `dotnet format --verify-no-changes`
- [x] T005 [P] `scripts/check.sh`: `dotnet build -warnaserror && dotnet test` (gate for every merge)
- [x] T006 [P] `docs/protocol/v1.md`: normative protocol spec (envelope, addresses, types, broadcast rules, delivery, errors) derived from `contracts/`; copy `contracts/message.schema.json` to `docs/protocol/message.schema.json`

---

## Phase 2: Foundational (blocking prerequisites — Phase A)

**⚠️ No user story can start before this phase is finished.**

### Contracts

- [x] T007 [P] [CORE] Enums in `src/AgentTeam.Contracts/Enums.cs`: MessageType, Priority, AgentRole, CliKind, AgentStatus, TaskStatus, RefKind, BoardProvider (values from data-model.md Message.type, Message.priority, Agent.role, Agent.cli_kind, Agent.status, Task.status, Ref.kind, Project.board_provider)
- [x] T008 [P] [CORE] `src/AgentTeam.Contracts/Errors.cs`: `ErrorCodes` constants and `TeamErrorDto{code,message,details}` from contracts/errors.md
- [x] T009 [P] [CORE] Request/response DTOs from contracts/rest-api.md in `src/AgentTeam.Contracts/Dtos/` (one file per area: Projects, Agents, Messages, Tasks, Contracts, Reservations, Events)
- [x] T010 [P] [CORE] `src/AgentTeam.Contracts/Routes.cs` (REST paths) and `McpToolNames.cs` (names from contracts/mcp-tools.md)
- [x] T011 [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Contracts/SerializationTests.cs`: camelCase JSON, enums as lowercase strings, MessageDto round-trip; a serialized MessageDto validates against `docs/protocol/message.schema.json` (test-only package `JsonSchema.Net`)
- [x] T012 [CORE] 🟢 `src/AgentTeam.Contracts/TeamJson.cs`: shared `JsonSerializerOptions` that make T011 pass

### Core primitives

- [x] T013 [P] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Domain/PrimitivesTests.cs`: `Result<T>`/`TeamError`, sortable ULID generation (`IIdGenerator`), `FakeClock`
- [x] T014 [CORE] 🟢 `src/AgentTeam.Core/Domain/Result.cs`, `Ids.cs`, `Abstractions/IClock.cs`, `IIdGenerator.cs`, `Testing/FakeClock.cs`
- [x] T015 [P] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Domain/NamesTests.cs`: regexes and reserved names for data-model.md Project.name, Team.name, Agent.name, Agent.role (reserved `all`, `human`, `lead` → `reserved_name`)
- [x] T016 [CORE] 🟢 `src/AgentTeam.Core/Domain/Names.cs`
- [x] T017 [P] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Domain/AddressTests.cs`: parsing of `name`, `name@team`, `@team`, `lead@team`, `human`, `@all`; malformed addresses → `validation_error` (data-model.md Message.to_raw)
- [x] T018 [CORE] 🟢 `src/AgentTeam.Core/Domain/Address.cs`
- [x] T019 [CORE] Interfaces in `src/AgentTeam.Core/Abstractions/`: `IProjectRepository`, `ITeamRepository`, `IAgentRepository`, `IMessageRepository`, `ITaskRepository`, `IContractRepository`, `IReservationRepository`, `IEventRepository`, `IUnitOfWork` (every method receives `ProjectId`, except `ListProjects`/`FindProjectByName`), `ITaskBoard`, `IInboxNotifier`, `IEventSink`, `ITokenService`
- [x] T020 [CORE] 🔴 Abstract repository contract suite `tests/AgentTeam.Core.Tests/RepositoryContracts/*ContractTests.cs` (CRUD, per-project uniqueness, transactions) run against the in-memory ones
- [x] T021 [CORE] 🟢 In-memory repositories in `src/AgentTeam.Core/Testing/InMemory*.cs` that make T020 pass
- [x] T022 [P] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/TokenServiceTests.cs`: 32-byte base64url token, stored as a SHA-256 hash (data-model.md Agent.token_hash), verification
- [x] T023 [CORE] 🟢 `src/AgentTeam.Core/Services/TokenService.cs`
- [x] T024 [P] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/EventServiceTests.cs`: records events with the kinds from data-model.md Event.kind, order by id, `after` cursor
- [x] T025 [CORE] 🟢 `src/AgentTeam.Core/Services/EventService.cs`
- [x] T026 [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/ProjectServiceInitTests.cs`: init creates the project (ULID id, valid name), the `default` team, the `human` agent and its token; `project.initialized` event
- [x] T027 [CORE] 🟢 `src/AgentTeam.Core/Services/ProjectService.cs` (Init, Get, List) (data-model.md Project.id, Project.name, Project.board_provider, Project.board_settings)

### Host, storage, CLI, MCP: skeletons

- [x] T028 [API] 🔴 Test `tests/AgentTeam.Server.Tests/Rest/HealthTests.cs` (WebApplicationFactory): `GET /api/v1/health` → `{status, version, protocolVersion}`; a `TeamError` thrown by a test endpoint becomes `problem+json` with `code` and the status from contracts/errors.md
- [x] T029 [API] 🟢 `src/AgentTeam.Server/ServerHost.cs` (DI, 127.0.0.1 binding, configurable port), `Rest/ErrorMapping.cs`, `Rest/HealthEndpoints.cs`
- [x] T030 [API] 🔴 Test `tests/AgentTeam.Server.Tests/Rest/AuthTests.cs`: valid bearer → AgentContext; missing/invalid → `unauthorized`; token from another project → `forbidden_project`
- [x] T031 [API] 🟢 `src/AgentTeam.Server/Auth/BearerAuth.cs`
- [x] T032 [API] 🔴 Test `tests/AgentTeam.Server.Tests/Rest/ProjectsEndpointsTests.cs`: `POST /projects` → 201 with `humanToken`; `GET /projects`, `GET /projects/{pid}`
- [x] T033 [API] 🟢 `src/AgentTeam.Server/Rest/ProjectsEndpoints.cs`
- [x] T034 [API] 🔴 Test `tests/AgentTeam.Storage.Sqlite.Tests/MigrationsTests.cs`: on first start creates `team.db` in data-dir, WAL active, `schema_migrations` = 1, all data-model.md tables with `project_id`; second start idempotent
- [x] T035 [API] 🟢 `src/AgentTeam.Storage.Sqlite/SqliteConnectionFactory.cs`, `MigrationRunner.cs`, `Migrations/0001_init.sql` (full data-model.md schema), `SqliteProjectRepository.cs`; run the T020 suite for projects against SQLite
- [x] T036 [CLI] 🔴 Test `tests/AgentTeam.Cli.Tests/ConfigTests.cs`: lookup of `.team/config.json` walking up the folders; `credentials.json` written with permissions 600 and read by `(projectId, agent)`; `--as`/`TEAM_AGENT`/default `human`; `team --version`
- [x] T037 [CLI] 🟢 `src/AgentTeam.Cli/Program.cs`, `Config/ProjectConfig.cs`, `Config/CredentialStore.cs`, `Client/TeamApiClient.cs` (base), `Output/Printer.cs` (human and `--json`)
- [x] T038 [MCP] 🔴 Test `tests/AgentTeam.Server.Tests/Mcp/McpConnectionTests.cs` (`ModelContextProtocol` client): connection to `/mcp/{projectId}` in a stateful session; nonexistent projectId → `project_not_found` error
- [x] T039 [MCP] 🟢 `src/AgentTeam.Server/Mcp/McpSetup.cs` (`AddMcpServer().WithHttpTransport(Stateful)`, `MapMcp("/mcp/{projectId}")`, resolving the project from the route) and `Mcp/McpSession.cs` (session → agent binding)

**Checkpoint (plan gate)**: Contracts and Core interfaces frozen, commit + tag `contracts-v1`.

---

## Phase 3: User Story 1 — Dev ↔ tester work handoff (P1) 🎯 MVP

**Goal**: two agents register, exchange handoffs/bugs, wake up with `wait`, acknowledge.
**Independent Test**: quickstart.md §3; 5 rounds with no losses or duplicates (SC-002).

### Core
- [x] T040 [US1] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/AgentServiceTests.cs`: new join; resume with same name/role/team (new token, inbox intact); `agent_name_conflict` with different role/team; reserved names; derived status `idle`/`busy`/`waiting`/`offline` after 10 min (FakeClock); leave; `agent.joined` event
- [x] T041 [US1] [CORE] 🟢 `src/AgentTeam.Core/Services/AgentService.cs` (data-model.md Agent.name, Agent.role, Agent.cli_kind, Agent.status, Agent.last_seen_at)
- [x] T042 [US1] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/MessagingSendTests.cs`: resolution of `name`/`name@team`/`human`; `recipient_not_found` without storing anything; duplicate recipients collapsed; body > 64 KB → `message_too_large`; `thread` default = id; `replyTo` from the same project; idempotency key → same message; message+receipt+event in one transaction; notifier signaled for every recipient
- [x] T043 [US1] [CORE] 🟢 `src/AgentTeam.Core/Services/MessagingService.cs` (Send) (data-model.md Message.to_raw, Message.type, Message.thread, Message.reply_to, Message.priority, Message.body, Message.refs, Message.idempotency_key, Receipt)
- [x] T044 [US1] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/InboxTests.cs`: order directive → urgent → high → normal → low → id; only unacknowledged by default; `deliveredAt` set on first read; single and multiple ack, idempotent; the sender sees the receipts
- [x] T045 [US1] [CORE] 🟢 Inbox, Ack, GetMessage in `MessagingService.cs` (data-model.md Receipt.delivered_at, Receipt.acked_at)
- [x] T046 [US1] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/WaitTests.cs`: immediate return if there are unacknowledged messages; unblocks within 200 ms when a message arrives; timeout → empty; cancellation without ack; `waiting` status during the wait
- [x] T047 [US1] [CORE] 🟢 `src/AgentTeam.Core/Services/InboxNotifier.cs` (TaskCompletionSource per agent) and `MessagingService.WaitAsync`
- [x] T048 [US1] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/ThreadTests.cs`: thread history in chronological order, within the project only
- [x] T049 [US1] [CORE] 🟢 `MessagingService.GetThread`

### Track 🅰 Storage + REST
- [x] T050 [P] [US1] [API] 🔴 Run the T020 suite (teams, agents, messages, receipts, events) against SQLite in `tests/AgentTeam.Storage.Sqlite.Tests/` → red
- [x] T051 [US1] [API] 🟢 `src/AgentTeam.Storage.Sqlite/` `SqliteTeamRepository`, `SqliteAgentRepository`, `SqliteMessageRepository` (receipts included), `SqliteEventRepository`, `SqliteUnitOfWork` (serialized writer, research.md R6)
- [x] T052 [P] [US1] [API] 🔴 Contract test `tests/AgentTeam.Server.Tests/Rest/AgentsEndpointsTests.cs`: join (resumed), agents, me, status, leave
- [x] T053 [US1] [API] 🟢 `src/AgentTeam.Server/Rest/AgentsEndpoints.cs`
- [x] T054 [P] [US1] [API] 🔴 Contract test `tests/AgentTeam.Server.Tests/Rest/MessagesEndpointsTests.cs`: send 201/200 idempotent, inbox, ack, get message, thread; `wait` → 200 within 2 s of sending, 204 on timeout, `timeoutSeconds` outside 1–120 → `validation_error`
- [x] T055 [US1] [API] 🟢 `src/AgentTeam.Server/Rest/MessagesEndpoints.cs`

### Track 🅱 MCP
- [x] T056 [P] [US1] [MCP] 🔴 Contract test `tests/AgentTeam.Server.Tests/Mcp/MessagingToolsTests.cs`: `join` binds the session; tool without join → `not_joined`; `whoami`, `list_members`, `set_status`, `send_message`, `read_inbox`, `ack_messages`, `get_thread`; `wait_for_messages` (max 60 s)
- [x] T057 [US1] [MCP] 🟢 `src/AgentTeam.Server/Mcp/AgentTools.cs`, `Mcp/MessagingTools.cs`

### Track 🅲 CLI
- [x] T058 [P] [US1] [CLI] 🔴 Test `tests/AgentTeam.Cli.Tests/MessagingCommandsTests.cs` (against a test ServerHost): `join` saves the token; `send` with `--type`, `--thread`, `--reply-to`, `--priority`, `--ref kind:value[:pushed]`, `--key`; `inbox` in human format (contracts/cli.md) and `--json`; `ack <id>`/`--all`; `thread`; `members`, `busy`, `idle`, `leave`
- [x] T059 [US1] [CLI] 🟢 `src/AgentTeam.Cli/Commands/AgentCommands.cs`, `Commands/MessageCommands.cs`
- [x] T060 [P] [US1] [CLI] 🔴 Test `tests/AgentTeam.Cli.Tests/WaitCommandTests.cs`: `wait` exits 0 and prints the messages; exit 10 at the total timeout with repeated long-polls; server down → exit 20 `server_unreachable` in < 3 s; no implicit ack
- [x] T061 [US1] [CLI] 🟢 `src/AgentTeam.Cli/Commands/WaitCommand.cs`

### Integration
- [x] T062 [US1] [E2E] 🔴 Test `tests/AgentTeam.E2E.Tests/DevTesterScenarioTests.cs`: real Kestrel server + temporary SQLite, dev and tester via CLI, 5 rounds of handoff → bug → handoff, zero losses/duplicates, order within the thread (SC-002)
- [x] T063 [US1] [E2E] 🟢 Fix whatever T062 brings up

**Checkpoint**: MVP usable from the terminal.

---

## Phase 4: User Story 2 — The human steps in (P1)

**Goal**: real-time view, priority directives, questions with answers.
**Independent Test**: quickstart.md §4.

### Core
- [x] T064 [US2] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/QuestionTests.cs`: `ask` sends a `question` and returns with the `answer` (`replyTo` = question id) or on timeout; `answer` to an id that is not a question → `validation_error`
- [x] T065 [US2] [CORE] 🟢 `src/AgentTeam.Core/Services/QuestionService.cs`
- [x] T066 [US2] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/EventStreamTests.cs`: subscription with team/agent/thread/type filters; resume from `Last-Event-ID`; `message.sent` includes the message
- [x] T067 [US2] [CORE] 🟢 `src/AgentTeam.Core/Services/EventStream.cs` (implements `IEventSink` with per-subscriber channels)

### Track 🅰
- [x] T068 [P] [US2] [API] 🔴 Contract test `tests/AgentTeam.Server.Tests/Rest/QuestionsAndEventsTests.cs`: `POST questions` 200/202; `GET events`; `GET events/stream` SSE receives a message within 2 s (SC-008) and resumes with `Last-Event-ID`
- [x] T069 [US2] [API] 🟢 `src/AgentTeam.Server/Rest/QuestionsEndpoints.cs`, `Rest/EventsEndpoints.cs`

### Track 🅱
- [x] T070 [P] [US2] [MCP] 🔴 Contract test `tests/AgentTeam.Server.Tests/Mcp/QuestionToolsTests.cs`: `ask` (≤ 60 s), `answer`
- [x] T071 [US2] [MCP] 🟢 `src/AgentTeam.Server/Mcp/QuestionTools.cs`

### Track 🅲
- [x] T072 [P] [US2] [CLI] 🔴 Test `tests/AgentTeam.Cli.Tests/HumanCommandsTests.cs`: default identity `human`; `send --type directive`; `ask --wait` prints the answer; `answer`; `watch` with filters prints the events as a stream
- [x] T073 [US2] [CLI] 🟢 `src/AgentTeam.Cli/Commands/QuestionCommands.cs`, `Commands/WatchCommand.cs`

### Integration
- [x] T074 [US2] [E2E] 🔴 Test `tests/AgentTeam.E2E.Tests/HumanScenarioTests.cs`: watch sees all traffic; directive first in the inbox; ask/answer
- [x] T075 [US2] [E2E] 🟢 Fixes

---

## Phase 5: User Story 3 — Native tools and parity (P1)

**Goal**: same operations and same errors from REST, MCP and CLI; automatic connection of the CLIs.
**Independent Test**: quickstart.md §8; parity tests (SC-006).

- [x] T076 [US3] [MCP] 🔴 Test `tests/AgentTeam.Server.Tests/Mcp/ToolCatalogTests.cs`: `tools/list` contains all the `McpToolNames` names with a description and parameter schema; invalid parameter (e.g. nonexistent `type`) → `isError` with `validation_error` and nothing stored; the *server instructions* summarize the TEAM.md rules
- [x] T077 [US3] [MCP] 🟢 `src/AgentTeam.Server/Mcp/ServerInstructions.cs`, tool descriptions, error mapping `Mcp/McpErrors.cs`
- [x] T078 [US3] [CLI] 🔴 Test `tests/AgentTeam.Cli.Tests/InitCommandTests.cs`: `init` creates `.team/config.json` (contracts/cli.md), `.mcp.json` with the `agent-team` entry bound to the project and merged without touching other entries, `TEAM.md`; saves the `human` token
- [x] T079 [US3] [CLI] 🟢 `src/AgentTeam.Cli/Commands/InitCommand.cs`, `Templates/TEAM.md` (rules: join, send at the end of each step, inbox between steps, directives first, `team wait` in the background, answer the human and then resume the role, push before a handoff, broadcast only to your own team)
- [x] T080 [US3] [E2E] 🔴 Parity test `tests/AgentTeam.E2E.Tests/ParityTests.cs`: for every operation in contracts/ (success and error) compare result and `code` across REST, MCP and CLI `--json`
- [x] T081 [US3] [E2E] 🟢 Align the discrepancies found
- [x] T082 [US3] Manual check (research.md R3): Copilot CLI and Claude Code see `agent-team` from `.mcp.json`; if Copilot does not accept the schema, add a test + writing of `.github/mcp.json` in `InitCommand`

---

## Phase 6: User Story 8 — Multiple projects, board as a parameter (P2)

**Goal**: multiple isolated projects on the same instance, board configured at init.
**Independent Test**: quickstart.md §2 + isolation (SC-009, SC-010).

### Core
- [x] T083 [US8] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/ProjectIsolationTests.cs`: two projects with teams and agents of the same names; no operation of any service in project A sees or modifies data of B
- [x] T084 [US8] [CORE] 🟢 Fixes in the services (project context mandatory everywhere)
- [x] T085 [US8] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/ProjectNamingAndBoardTests.cs`: duplicate name (case-insensitive) → `project_name_conflict` with `suggestion`; board change; `ITaskBoard` resolved from the project's provider (`local`); unknown provider → `validation_error`
- [x] T086 [US8] [CORE] 🟢 `ProjectService` (naming, UpdateBoard), `src/AgentTeam.Core/Boards/TaskBoardResolver.cs` (data-model.md Project.name, Project.board_provider, Project.board_settings)

### Track 🅰
- [x] T087 [P] [US8] [API] 🔴 Test `tests/AgentTeam.Storage.Sqlite.Tests/IsolationTests.cs`: the same suite as T083 on SQLite (SC-009)
- [x] T088 [US8] [API] 🟢 Fixes in the SQLite repositories
- [x] T089 [P] [US8] [API] 🔴 Contract test `tests/AgentTeam.Server.Tests/Rest/ProjectBoardEndpointsTests.cs`: `409` with suggestion; `PATCH board`; A's token on B's route → `forbidden_project`
- [x] T090 [US8] [API] 🟢 `ProjectsEndpoints.cs` (board, conflicts)

### Track 🅱
- [x] T091 [P] [US8] [MCP] 🔴 Test `tests/AgentTeam.Server.Tests/Mcp/McpIsolationTests.cs`: a session on `/mcp/A` does not see B's data; join with B's token on `/mcp/A` rejected
- [x] T092 [US8] [MCP] 🟢 Fixes in `McpSetup.cs`/`McpSession.cs`

### Track 🅲
- [x] T093 [P] [US8] [CLI] 🔴 Test `tests/AgentTeam.Cli.Tests/ProjectCommandsTests.cs`: `init --name --board local`; a conflict shows the suggestion; `projects`; `status`; `--project` override; outside a project → `project_not_found`; from a subfolder uses the right project
- [x] T094 [US8] [CLI] 🟢 `src/AgentTeam.Cli/Commands/ProjectCommands.cs`
- [x] T095 [US8] [E2E] 🔴 Test `tests/AgentTeam.E2E.Tests/MultiProjectTests.cs`: two projects with 2 and 3 agents of the same names, traffic in parallel, zero crossovers; `init` < 1 min (SC-010)
- [x] T096 [US8] [E2E] 🟢 Fixes

---

## Phase 7: User Story 4 — Tech lead and task board (P2)

**Goal**: tasks with statuses, assignments, atomic claiming, notifications to the lead.
**Independent Test**: quickstart.md §5 (tasks).

### Core
- [x] T097 [US4] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/TaskServiceTests.cs`: create with sequential `number` `T-n`; assignment → `task` message; dependencies; `externalId`/`externalUrl`; allowed transitions and `invalid_transition` (diagram in data-model.md Task); `blocked` without reason → `validation_error`; `blocked`/`review` → `status` message to the lead or to `human`; history; `version_conflict`
- [x] T098 [US4] [CORE] 🟢 `src/AgentTeam.Core/Services/TaskService.cs`, `src/AgentTeam.Core/Boards/LocalTaskBoard.cs` (data-model.md Task.number, Task.title, Task.description, Task.status, Task.assignee, Task.refs, Task.external_id, Task.external_url, Task.version)
- [x] T099 [US4] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/TaskClaimConcurrencyTests.cs`: 10 concurrent claims on the same free task → one wins, 9 `task_already_claimed` with `assignee`
- [x] T100 [US4] [CORE] 🟢 Atomic claim in the in-memory repositories and in the service

### Track 🅰
- [x] T101 [P] [US4] [API] 🔴 T020 suite (tasks, dependencies, history) + T099 against SQLite
- [x] T102 [US4] [API] 🟢 `src/AgentTeam.Storage.Sqlite/SqliteTaskRepository.cs` (`UPDATE ... WHERE assignee IS NULL AND version = ?`)
- [x] T103 [P] [US4] [API] 🔴 Contract test `tests/AgentTeam.Server.Tests/Rest/TasksEndpointsTests.cs`: create, list with filters, get by id and `T-n`, claim 409, assign, status
- [x] T104 [US4] [API] 🟢 `src/AgentTeam.Server/Rest/TasksEndpoints.cs`

### Track 🅱
- [x] T105 [P] [US4] [MCP] 🔴 Contract test `tests/AgentTeam.Server.Tests/Mcp/TaskToolsTests.cs`: `list_tasks`, `get_task`, `create_task`, `claim_task`, `assign_task`, `update_task_status`
- [x] T106 [US4] [MCP] 🟢 `src/AgentTeam.Server/Mcp/TaskTools.cs`

### Track 🅲
- [x] T107 [P] [US4] [CLI] 🔴 Test `tests/AgentTeam.Cli.Tests/TaskCommandsTests.cs`: `board`, `task add/show/claim/assign/move`
- [x] T108 [US4] [CLI] 🟢 `src/AgentTeam.Cli/Commands/TaskCommands.cs`
- [x] T109 [US4] [E2E] 🔴 Test `tests/AgentTeam.E2E.Tests/LeadBoardScenarioTests.cs`: the lead creates 3 tasks, two agents claim concurrently, blocked notifies the lead
- [x] T110 [US4] [E2E] 🟢 Fixes

---

## Phase 8: User Story 5 — Shared contracts (P2)

**Goal**: versioned publishing and notifications to subscribers.
**Independent Test**: quickstart.md §5 (contracts).

- [x] T111 [US5] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/ContractServiceTests.cs`: first publication v1, then v2; old versions readable and immutable; > 256 KB → `message_too_large`; subscribe/unsubscribe; on every version a `contract` message to subscribers (not to the author) with `refs` `contract:name@n`; `contract_not_found`
- [x] T112 [US5] [CORE] 🟢 `src/AgentTeam.Core/Services/ContractService.cs` (data-model.md Contract, contract_versions.content, contract_subscriptions)
- [x] T113 [P] [US5] [API] 🔴 T020 suite (contracts) against SQLite + contract test `tests/AgentTeam.Server.Tests/Rest/ContractsEndpointsTests.cs`
- [x] T114 [US5] [API] 🟢 `src/AgentTeam.Storage.Sqlite/SqliteContractRepository.cs`, `src/AgentTeam.Server/Rest/ContractsEndpoints.cs`
- [x] T115 [P] [US5] [MCP] 🔴 Contract test `tests/AgentTeam.Server.Tests/Mcp/ContractToolsTests.cs`
- [x] T116 [US5] [MCP] 🟢 `src/AgentTeam.Server/Mcp/ContractTools.cs`
- [x] T117 [P] [US5] [CLI] 🔴 Test `tests/AgentTeam.Cli.Tests/ContractCommandsTests.cs`: `contract publish <name> <file>`, `show --version`, `list`, `subscribe`
- [x] T118 [US5] [CLI] 🟢 `src/AgentTeam.Cli/Commands/ContractCommands.cs`

---

## Phase 9: User Story 6 — File reservations (P3)

**Goal**: advisory reservations with explicit conflicts.
**Independent Test**: quickstart.md §5 (reservations).

- [x] T119 [US6] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/ReservationServiceTests.cs`: overlap algorithm from research.md R10 (cases: `src/auth/**` vs `src/auth/login.cs`, `src/a/**` vs `src/b/**`, identical patterns); default expiry 120 min; release only by the owner or `human`; conflict with `agent, patterns, expiresAt`; events
- [x] T120 [US6] [CORE] 🟢 `src/AgentTeam.Core/Services/ReservationService.cs`, `Domain/PatternOverlap.cs` (data-model.md FileReservation.patterns, FileReservation.expires_at, FileReservation.released_at)
- [x] T121 [P] [US6] [API] 🔴 T020 suite (reservations) against SQLite + contract test `tests/AgentTeam.Server.Tests/Rest/ReservationsEndpointsTests.cs`
- [x] T122 [US6] [API] 🟢 `src/AgentTeam.Storage.Sqlite/SqliteReservationRepository.cs`, `src/AgentTeam.Server/Rest/ReservationsEndpoints.cs`
- [x] T123 [P] [US6] [MCP] 🔴 Contract test `tests/AgentTeam.Server.Tests/Mcp/ReservationToolsTests.cs`
- [x] T124 [US6] [MCP] 🟢 `src/AgentTeam.Server/Mcp/ReservationTools.cs`
- [x] T125 [P] [US6] [CLI] 🔴 Test `tests/AgentTeam.Cli.Tests/ReservationCommandsTests.cs`: `reserve`, `release`, `reservations`
- [x] T126 [US6] [CLI] 🟢 `src/AgentTeam.Cli/Commands/ReservationCommands.cs`

---

## Phase 10: User Story 7 — Multiple teams and broadcast (P3)

**Goal**: multiple teams, `@team`, `lead@team`, `@all` with the broadcast rules.
**Independent Test**: quickstart.md §6.

- [x] T127 [US7] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/BroadcastTests.cs`: team creation with lead; `@<own team>` allowed for everyone (excluding the sender); `@<other team>` and `@all` only `human`/`lead`, otherwise `broadcast_forbidden`; `lead@team` without a lead → `recipient_not_found`; `@all` covers all teams of the project and no other project
- [x] T128 [US7] [CORE] 🟢 `src/AgentTeam.Core/Services/TeamService.cs`, broadcast rules in `MessagingService` (data-model.md Team.lead_agent, Message.to_raw)
- [x] T129 [P] [US7] [API] 🔴 Contract test `tests/AgentTeam.Server.Tests/Rest/TeamsEndpointsTests.cs` + `broadcast_forbidden` on `POST messages`
- [x] T130 [US7] [API] 🟢 `src/AgentTeam.Server/Rest/TeamsEndpoints.cs`
- [x] T131 [P] [US7] [MCP] 🔴 Test `tests/AgentTeam.Server.Tests/Mcp/BroadcastToolsTests.cs`: `send_message` to `@all` from a dev → `broadcast_forbidden`
- [x] T132 [US7] [MCP] 🟢 Error mapping and tool description
- [x] T133 [P] [US7] [CLI] 🔴 Test `tests/AgentTeam.Cli.Tests/TeamCommandsTests.cs`: `team create --lead`, `join --team`, `send @all` from human
- [x] T134 [US7] [CLI] 🟢 `src/AgentTeam.Cli/Commands/TeamCommands.cs`
- [x] T135 [US7] [E2E] 🔴 Test `tests/AgentTeam.E2E.Tests/MultiTeamScenarioTests.cs` (scenario from quickstart.md §6)
- [x] T136 [US7] [E2E] 🟢 Fixes

---

## Phase 11: Polish & cross-cutting (Phase C)

- [x] T137 [E2E] 🔴 Test `tests/AgentTeam.E2E.Tests/RestartTests.cs`: stopping the server with an open `wait` → the CLI ends with a recoverable error; on restart messages, tasks, contracts intact (SC-003)
- [x] T138 [E2E] 🟢 Fixes (clean shutdown of long-polls)
- [x] T139 [P] [E2E] 🔴 Load test `tests/AgentTeam.E2E.Tests/LoadTests.cs`: 20 waiting agents, delivery p95 < 2 s (SC-001, SC-007)
- [x] T140 [E2E] 🟢 Optimizations if needed
- [x] T141 [P] [CLI] `team serve` (options `--port`, `--data-dir`) and `dotnet pack` packaging as the `team` tool; local install test from `./nupkg`
- [x] T142 [P] `README.md`: what it is, installation, short quickstart, link to `docs/protocol/v1.md`
- [ ] T143 Run `quickstart.md` in full, including the real trial with Copilot CLI + Claude Code (SC-004, SC-005), and record the outcomes
- [x] T144 Remove the Sync Impact Report from the constitution before merging into `main`

---

## Dependencies & Execution Order

### Mapping to the plan's phases
- **Phase A (one session, sequential)**: Phase 1 → Phase 2 (T001–T039; T028–T039 can go to the tracks) → all **[CORE]** tasks of Phases 3–10 in story order.
- **Phase B (three sessions in parallel, separate worktrees)**: after the `contracts-v1` gate
  - 🅰 `001-track-api`: all **[API]** tasks in story order
  - 🅱 `001-track-mcp`: all **[MCP]** tasks in story order
  - 🅲 `001-track-cli`: all **[CLI]** tasks in story order
  - A track task for story N requires the [CORE] tasks of story N to be completed.
    Phase B can therefore start as soon as the US1 Core is finished, while Phase A continues
    on the following stories (pipeline).
  - MCP and CLI work with the in-memory repositories until 🅰 has merged SQLite.
- **Phase C (sequential)**: merge 🅰 → 🅱 → 🅲, then the **[E2E]** tasks and Phase 11.

### Dependencies between stories
- US1 is the base of all of them (agents, messages).
- US2, US3 depend on US1. US8 depends on US1. US4 depends on US1 and US8 (board).
- US5, US6, US7 depend only on US1.

### Within each story
🔴 test → 🟢 impl; Core → adapters (API/MCP/CLI) → E2E.

## Parallel Example: User Story 1

```text
# After T040–T049 [CORE]:
Session 🅰: T050 → T051, T052 → T053, T054 → T055
Session 🅱: T056 → T057
Session 🅲: T058 → T059, T060 → T061
# Then Phase C: T062 → T063
```

## Implementation Strategy

1. **MVP**: Phase 1, Phase 2, Phase 3 (US1) → `team` from the terminal works for dev ↔ tester.
2. Add US2 and US3 → real use with the human and with Copilot/Claude via MCP.
3. US8 → multiple projects; then US4, US5, US6, US7.
4. Every checkpoint: `scripts/check.sh` green, commit, demo from the quickstart.
