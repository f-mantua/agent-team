# Agent Team Constitution

Agent Team is a protocol and a framework that let sessions of AI agents running in different CLIs
(GitHub Copilot CLI, Claude Code, Codex, …) collaborate like a real team: tech lead, devs,
testers, teams of teams. It consists of a .NET Core, a server exposing a REST API and MCP, and a
`team` CLI. Everything — code, identifiers, comments, messages, logs and documentation — is in
English.

## Core Principles

### I. Protocol-First
The protocol (message envelope, message types, task statuses, delivery rules) is a versioned
specification in `docs/protocol/` and precedes every implementation.
- Every message MUST carry `protocolVersion`.
- A protocol change MUST be made in the spec first, then in the code.
- Incompatible changes MUST increment the protocol's major version.
Rationale: agents from different vendors can interoperate only if the contract is explicit and stable.

### II. One Core, thin adapters
All domain logic lives in `Team.Core`. REST API, MCP server and CLI are thin adapters.
- Adapters MUST NOT contain business logic (domain validation, routing, statuses).
- The same operation MUST produce the same result from any surface (API, MCP, CLI).
- The server is the only process that writes to storage; CLI and MCP go through the server's Core.
Rationale: three interfaces, one behavior; avoids divergence and races on storage.

### III. Agent-Agnostic
The system MUST NOT depend on a specific agent CLI.
- Every capability MUST be usable both via shell command (`team …`) and via MCP tool.
- The behavior expected from agents is documented in an instructions file (`TEAM.md`)
  readable by any CLI.
- Waking up a waiting agent MUST work with a simple background process (`team wait`) without
  requiring proprietary hooks; hooks are optional optimizations.
Rationale: the goal is to make heterogeneous CLIs collaborate, not to be tied to a vendor.

### IV. TDD and Contract Tests (NON-NEGOTIABLE)
- Development MUST follow TDD strictly: for every behavior, first write a failing test (red),
  then the minimal code that makes it pass (green), then refactor (refactor). No production code
  without a red test that requires it.
- In `tasks.md` every implementation task MUST be preceded by its test task; the test MUST be
  seen failing before implementing.
- Commits SHOULD make the cycle visible (red test → implementation → refactor).
- Every REST endpoint and every MCP tool MUST have a contract test verifying its input/output.
- Every documented team scenario (e.g. dev ↔ tester) MUST have an end-to-end test.
- Build and tests MUST be green before every merge into `main`.
Rationale: several agents work in parallel on different components; tests are the contract that
prevents them from breaking each other.

### V. Local-First and Simplicity
- v1 MUST work on a single machine without external services: one SQLite database per server
  instance (multi-project, isolated projects), server listening only on `127.0.0.1`.
- External integrations (GitHub Projects/Issues, etc.) MUST be optional modules behind Core
  interfaces and MUST NOT be required for basic operation.
- YAGNI: no abstraction or feature without a scenario that requires it.
Rationale: it must be trivial to install and to understand; complexity is added only when needed.

### VI. Durability and Observability
- Messages are append-only: they MUST NOT be deleted or modified after sending
  (read/ack state is separate data).
- At-least-once delivery with explicit `ack`; every message has a unique sortable ID (ULID)
  and consumers MUST be idempotent.
- Every relevant event (send, ack, task status change, join/leave) MUST be logged in structured
  form and be viewable by the human (`team watch`).
Rationale: in a team of agents a lost message is lost work; we must be able to reconstruct
what happened.

### VII. Human in Command
- The human is a first-class participant (`human`), can write to any agent or team and see all
  the traffic.
- The human's `directive` messages MUST take priority over any other work.
- The system MUST NOT prevent the human from interacting directly with an agent session
  (waiting or working).
Rationale: agents are collaborators; the human remains responsible for decisions.

### VIII. Maintainability
- Code MUST be maintainable by someone new to it: one responsibility per class, dependencies on
  abstractions where a second implementation or a test double is needed, names that say what a
  thing does.
- A change MUST NOT grow a large file or a large method further: source files over 400 lines and
  methods over 60 lines are frozen; new behaviour goes into a new, focused type. The gate
  enforces a size ratchet that may only go down.
- A rule, convention or helper MUST exist once: before writing code, look for what already does
  it and reuse or extend it. This applies to tests too: shared setup lives in fixtures and
  builders, and tests are named after the behaviour they prove, not after a review round.
- Every change leaves the code it touches at least as clean as it found it (boy-scout rule);
  larger clean-ups become their own tasks instead of being mixed into a fix.
- Every pull request gets a structural review against `docs/review-checklist.md` as well as a
  correctness review; a structural BLOCKING finding stops the merge like a failing test.
Rationale: many agents change the same code in parallel; without explicit limits each change is
locally reasonable and the whole drifts into large classes and duplicated rules that no one can
safely change (the 2026-12-29 maintainability review).

## Technical Constraints

- Platform: .NET 11 (STS, supported until November 2028; Dependabot also proposes new .NET major
  versions, and one is merged only together with the target framework, `global.json` and docs),
  latest C#, `Nullable` enabled, `TreatWarningsAsErrors`.
- Server: ASP.NET Core Minimal API; MCP via the official `ModelContextProtocol.AspNetCore` SDK
  (HTTP transport) hosted in the same process as the API.
- Storage: a single database per server instance, multi-project. v1: SQLite
  (`Microsoft.Data.Sqlite`), WAL mode, file `~/.agent-team/team.db`, created on first start with
  versioned migrations. Access only through repository interfaces in the Core that MUST
  require the project context in every operation (no query without a project), so that we can
  move to a server engine (e.g. Postgres) without touching the domain.
- Project configuration in `.team/config.json` in the project folder (committable, no secrets);
  instance data and secrets in `~/.agent-team/`.
- CLI: `System.CommandLine`, distributed as a `dotnet tool` with the `team` command; human-readable
  output and `--json` for agents/scripts.
- Tests: xUnit; integration tests with `WebApplicationFactory`.
- Serialization: camelCase JSON; dates in UTC ISO-8601.
- v1 security: loopback only, no authentication; the design MUST allow adding per-agent tokens
  without incompatible changes to the protocol.
- Cross-platform: Linux (including WSL), Windows, macOS.

## Development Workflow

- We follow the Spec Kit flow: constitution → specify → (clarify) → plan → tasks → implement.
- Shared contracts (`Team.Contracts`: DTOs, REST endpoints, MCP tool list, DB schema) MUST be
  defined and committed before starting parallel work.
- Parallel work between agents happens on separate git worktrees/branches, one per component
  (e.g. `api`, `mcp`, `cli`); each branch touches only its own project plus its own tests.
- A change to `Team.Contracts` during parallel work MUST be communicated to the other agents
  before the merge and reflected in the spec.
- Commits in Conventional Commits style; merge into `main` only with green build and tests.
- Language: all code, identifiers, comments, log messages, user- and agent-facing messages
  (CLI output, errors, `TEAM.md`), documentation, specs and commit messages MUST be written in
  English.

## Governance

This constitution takes precedence over every other project practice. Plans (`plan.md`) and
tasks (`tasks.md`) MUST verify compliance with the principles; every exception MUST be justified
in the plan's "Complexity Tracking" section.

Amendments: proposed as a change to this file with a rationale, approved by the human owner of
the project, with a version update:
- MAJOR: removal or incompatible redefinition of a principle;
- MINOR: a new principle or section, or a substantial expansion;
- PATCH: clarifications and non-semantic corrections.

**Version**: 1.5.0 | **Ratified**: 2026-11-28 | **Last Amended**: 2026-12-30
