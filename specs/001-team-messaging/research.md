# Research: Team Messaging v1

Date: 2026-11-28. Each entry: **Decision** · **Rationale** · **Alternatives considered**.

## R1. Runtime and package versions

- **Decision**: .NET 10 (SDK 10.0.404, LTS). Packages:
  `ModelContextProtocol.AspNetCore` 2.4.0, `Microsoft.Data.Sqlite` 10.0.15, `System.CommandLine`
  3.0.0, `Ulid` 1.4.1, `Microsoft.AspNetCore.Mvc.Testing` 10.0.15, `xunit.v3` 4.0.x,
  `ModelContextProtocol` (client) 2.4.0 in the MCP tests.
- **Rationale**: LTS until the end of 2028, required by the constitution. .NET 11 is out but is STS.
  The chosen versions have been published for at least 2 weeks.
- **Alternatives**: .NET 11 (STS, short support cycle); Dapper on top of SQLite (rejected: few
  queries, plain ADO.NET is enough and has no dependencies); EF Core (rejected: heavy, migrations
  less controllable, needless overhead for ~14 tables).

## R2. Hosting MCP in the same process as the API

- **Decision**: `builder.Services.AddMcpServer().WithHttpTransport(o => o.SessionMode = Stateful)
  .WithTools<...>()` and `app.MapMcp("/mcp/{projectId}")`.
- **Rationale**: `MapMcp(pattern)` uses `MapGroup(pattern)`, so it accepts route parameters: the
  project is in the URL and every MCP session is bound to a project (FR-034/035). **Stateful**
  mode (the SDK default is stateless) allows binding the MCP session to the agent after the
  `join` tool, so agents do not have to pass their identity again on every call.
- **Fallback**: every tool accepts an optional `agent` + `token` parameter; if the session is not
  bound (e.g. server restart) the tool responds `not_joined` and the agent calls `join` again
  (which resumes the same name and recovers the inbox).
- **Alternatives**: a separate stdio MCP server calling the REST API (rejected: one more process
  per session and a different config per CLI); project via an `X-Team-Project` header (valid,
  kept as an alternative: both CLIs support headers in `.mcp.json`).

## R3. MCP configuration for the CLIs

- **Decision**: `team init` writes `.mcp.json` in the project root:
  `{"mcpServers":{"agent-team":{"type":"http","url":"http://127.0.0.1:5199/mcp/<projectId>"}}}`.
- **Rationale**: Copilot CLI 1.0.117 loads the workspace config from `.mcp.json` or
  `.github/mcp.json` (verified with `copilot mcp --help`); Claude Code reads `.mcp.json`. A single
  file for both CLIs. If the file already exists, `init` merges the `agent-team` entry without
  touching the others.
- **To verify during implementation**: that Copilot accepts exactly the same schema as Claude
  (`type: "http"`); otherwise `init` also writes `.github/mcp.json` in the Copilot format.

## R4. Wake-up: `team wait` = HTTP long-poll

- **Decision**: endpoint `GET .../inbox/wait?timeoutSeconds=N` (N ≤ 120) that responds as soon as
  there is at least one unacknowledged message, otherwise `204` when it expires.
  `team wait --timeout 600` repeats the long-polls until the total timeout. In the Core an
  in-process `IInboxNotifier` (one `TaskCompletionSource` per agent, signaled on every delivery)
  avoids polling the database.
- **Rationale**: works with any CLI that runs a command in the background (FR-014/015), sub-second
  latency (SC-001), no implicit acknowledgement (FR-016): `wait` returns but does not ack.
  The same long-poll works against a remote server (door open for v3).
- **Alternatives**: polling the DB every N seconds (latency and load); SSE/WebSocket for `wait`
  (pointless: the command must exit to wake the agent); MCP notifications (CLIs do not forward
  them to the model).
- In the `wait_for_messages` MCP tool the maximum timeout is 60 s (CLIs apply timeouts to tool
  calls); the documentation for agents recommends `team wait` in the background.

## R5. Real-time view (`team watch`)

- **Decision**: Server-Sent Events on `GET .../events/stream` with filters (team, agent, thread,
  type) and `Last-Event-ID` to resume.
- **Rationale**: one-directional, native in ASP.NET Core 10 (`TypedResults.ServerSentEvents`),
  easy to consume from the CLI. SC-008 (< 2 s).

## R6. Storage: a single SQLite per instance

- **Decision**: `~/.agent-team/team.db` (override with `--data-dir` / `AGENT_TEAM_HOME`),
  `journal_mode=WAL`, `foreign_keys=ON`, `busy_timeout=5000`. Embedded, numbered SQL migrations
  (`0001_init.sql`, …) applied at startup in a transaction, version in the `schema_migrations`
  table. A single serialized write connection (`SemaphoreSlim`) + concurrent reads.
- **Rationale**: the server is the only process that writes (constitution II); 20 agents (SC-007)
  generate a negligible load for SQLite. Every table has `project_id` and every repository method
  receives a `ProjectId`: isolation (FR-034, SC-009) is structural and covered by tests.
- **Alternatives**: one DB per project (rejected by the user: less cloud-oriented); LiteDB
  (less standard, harder migration to Postgres).

## R7. Identifiers and ordering

- **Decision**: ULIDs for projects, messages, tasks, events, reservations (`Ulid` package),
  serialized as a 26-character string. Chronological order = lexicographic order.
- **Rationale**: unique without coordination, sortable (FR-005), safe for multiple machines (v3).

## R8. Agent identity and tokens

- **Decision**: `join` returns an opaque token (32 random bytes, base64url), stored by the server
  as a SHA-256 hash. The CLI saves tokens in `~/.agent-team/credentials.json` indexed by
  `projectId` + agent; commands use `--as <agent>` or the `TEAM_AGENT` variable. The human is
  the `human` agent, created by `team init` with its token saved automatically. REST: header
  `Authorization: Bearer <token>`.
- **Rationale**: several agents work in the same folder (dev and tester in the same repo), so
  the folder identifies the project but not the agent. The token is already in the protocol for v3
  (FR-039). Re-`join` with the same name from the same machine = resume (new token, inbox
  intact); in v1 resume is always allowed (no user authentication).

## R9. Project detection

- **Decision**: the CLI walks up from the current folder until it finds `.team/config.json`
  (like git with `.git`); override `--project <id|name>`. In MCP the project comes from the URL.
  `.team/config.json` is committable; `team init` adds to the project's `.gitignore` only any
  local entries (no secret lives in `.team/`).

## R10. File reservations: overlap detection

- **Decision**: glob-style patterns relative to the project root. Two patterns overlap if the
  static prefix (up to the first wildcard character) of one is a prefix of the other, or if one
  of the two, without wildcards, matches the other (`Microsoft.Extensions.FileSystemGlobbing`).
  Default expiry 2 h, renewable.
- **Rationale**: conservative (it may report false conflicts, never miss real ones); advisory,
  so a false positive costs little.

## R11. Uniform errors across surfaces

- **Decision**: the Core returns `Result<T>` with `TeamError(code, message, details)`; stable codes
  listed in `contracts/errors.md`. REST → `application/problem+json` with `code`; MCP →
  tool result `isError: true` with the same JSON; CLI → message on stderr and mapped exit code.
- **Rationale**: SC-006 (same behavior) becomes verifiable by comparing codes.

## R12. Starting the server

- **Decision**: `team serve` (in the foreground) starts the ASP.NET Core host in-process; default
  port 5199 on `127.0.0.1`, configurable in `~/.agent-team/server.json` or `--port`. The other
  commands, if the server does not respond, fail in < 3 s with `server_unreachable` and the hint
  `team serve`. Automatic background start postponed.
- **Rationale**: a single tool to install (`dotnet tool install`), explicit behavior.

## R13. End-to-end tests with simulated agents

- **Decision**: E2E tests that start the server with `WebApplicationFactory` (real Kestrel port
  for the CLI tests) and run the CLI commands in-process (`RootCommand.Parse(...).InvokeAsync`)
  simulating dev and tester; MCP tests with the `ModelContextProtocol` SDK client. Manual
  verification with Copilot CLI + Claude Code described in `quickstart.md` (SC-005).

## Implementation notes (Phase A)

- **R11 revised**: the Core reports errors with `TeamException(code, message, details)` instead of
  `Result<T>`; adapters translate it (REST: `ErrorMapping` middleware; MCP: `isError`; CLI: exit
  code). HTTP/exit mapping in `AgentTeam.Contracts.ErrorCatalog`, the single source.
- **Clock**: .NET's `TimeProvider` is used (in tests `FakeTimeProvider`) instead of `IClock`.
- **Storage**: a single `ITeamStore` abstraction with `ReadAsync`/`WriteAsync`; every `WriteAsync`
  is a serialized transaction (it makes claims and task numbering atomic).
- **Broadcast**: `@team` and `@all` do not include the human (who sees everything with `team watch`).
- **Names**: agent names, team names and addresses are normalized to lowercase.
- The REST endpoints of US1 and of teams were written in Phase A to unblock the CLI track.
- **Multiple sessions per agent** (found by the parity test): a resume join adds a token
  without revoking the previous ones (`agent_tokens` table, migration 0002), because the same
  agent uses the MCP `join` and the CLI token for `team wait`. `leave` revokes them all.
- **R3 verified (Copilot CLI 1.0.117)**: Copilot recognizes the `.mcp.json` generated by
  `team init`, but loads workspace MCP servers only if the folder is trusted (`trustedFolders` in
  `~/.copilot/config.json`, or approval at startup). To be documented in README and TEAM.md.
  Verification with Claude Code and a trial with real agents: still to do (T082/T143).
