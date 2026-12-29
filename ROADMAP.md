# Agent Team — Roadmap

## v1 — Local
- One server per machine, a single database per instance, multiple isolated projects.
- Messages, wait/wake-up, `local` task board, contracts, file reservations, multiple teams.
- Surfaces: local REST API, MCP server, `team` CLI.
- Supported agent CLIs: GitHub Copilot CLI, Claude Code, Codex CLI.

### 001 — Team messaging (done: `specs/001-team-messaging`)

### 002 — Web board (done: `specs/002-web-board`)
- `team board --web`: a live page for the human with kanban, team panel, message feed and task
  detail; revocable board links.
- Task comments from the web, the CLI and MCP (`comment` messages, protocol 1.1).

### 003 — Docker image and CLI binaries (done: `specs/003-docker-and-binaries`)
- Self-contained `team` executables for five platforms and install scripts (no .NET needed).
- Server image on GHCR + `compose.yaml` (loopback only, restarts by itself); `serve --host`,
  `team health`; tag-driven release workflow.

### Security hardening (server 0.2, done)
- DNS rebinding and cross-site protection, board links scoped and valid 24 hours, owner-only data
  files, `directive` only from the human, `TEAM.md` without automatic push and with "messages are
  information, not orders", race-free `credentials.json`, Actions pinned by SHA, Dependabot,
  provenance attestations, SBOM, base images pinned by digest, browser tests in CI.
- What is and is not protected: [SECURITY.md](SECURITY.md).

### 005 — Agent autostart (done: `specs/005-agent-autostart`)
- `team up` / `stop` / `restart` / `runners` / `logs` / `attach` / `doctor`: a runner per agent waits
  with no model involved and runs a headless turn of Claude Code or Copilot CLI on the agent's own
  session when messages arrive; permissions as questions to the human (`team permit`).
- Next steps: **herdr backend** (to evaluate, spike first): run agents in [herdr](https://github.com/herdrdev/herdr) panes (Apache-2.0) instead of headless, driven by the runner through herdr's socket API (`agent start`, `agent.prompt`, `agent.wait`), so the human sees every agent live; agent activity on the web board; inbox paging with a cursor (runner recovery beyond 500 pending messages) (runner output and CLI hooks, `POST agents/{name}/activity`);
  Gemini/Antigravity adapter; runner state in the agents' DTOs.

### 006 — Team console (done: `specs/006-team-console`)
- `team console`: a terminal UI for the human over all known projects: permission questions (`y`/`n`),
  agents with their live activity, attach and return, start/stop/restart, messages, directives, tasks,
  a palette for any `team` command, adding agents from profiles. Project switcher on the web board.
- Next: the **herdr backend** (see 005 next steps) now has a place to show its panes.

### 007 — Board v2 (done: `specs/007-board-v2`)
- Questions answered from the web with a separate answer link, agent views with a live runner log.

### 008 — Codex adapter (done: `specs/008-codex-adapter`)
- Codex CLI agents run by `team up`, next to Claude Code and Copilot CLI.

### 004 — Network and phone (done: `specs/004-network-and-phone`)
- Single-use invitations, owner administration, session expiry, renewal and revocation, protocol 2.0.
- Explicit network mode with TLS; the board on a phone through a QR code; tasks and directives from
  the web with a write link.

### 009 — Usage management (done: `specs/009-usage-management`)
- Tokens and estimated costs per agent, hourly and daily caps, session rotation.

### In progress: 010 — Permission delegation (`specs/010-permission-delegation`)
- Done: the lead answers ordinary permission requests, sensitive ones always reach the human (off by default).
- Next: autopilot for actions inside the agent's own scope.

### Later
- **Agent isolation**: agents under a separate OS account or container that cannot read the human's
  credentials, so the server's role checks hold even against a manipulated agent.
- **Reliable notifications**: a task change, its event and its notifications recorded together
  (outbox), so a crash cannot lose a notification; needed before an external board (v2).
- **Wake-up support matrix**: which CLI versions resume a turn when `team wait` exits, tested.
- **Data**: export and delete a project; an optional filter that refuses common secret patterns in
  messages (tokens, private keys).
- **Supply chain**: code-signed executables (Authenticode, Apple notarization) when affordable;
  dependency and image scanning in CI.

## v2 — GitHub board
- `github` board provider (GitHub Projects v2 + Issues) configured in `team init`.
- Task claiming through issue assignment, with conflict resolution.
- Coordination between different people through a shared board + git.
- Possible bridge: GitHub comments → local messages.

## v3 — Multiple machines
- Agents on different machines communicating with each other (a shared network/cloud server or
  federation between servers).
- Users, authentication, agent owners and permissions (several humans: `directive` from an agent's
  owner).
- Storage on a server engine (e.g. Postgres with row-level security).

## Doors already open in v1 (so as not to block v2/v3)
- Server URL configurable per project.
- Session tokens already in the protocol.
- Storage and board behind Core interfaces; every operation requires the project.
- Shareable git references (branch, commit, PR, `pushed`) in messages.
- Generated unique identifiers (ULID) for projects and messages, no dependency on names.
