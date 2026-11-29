# Agent Team — Roadmap

## v1 — Local
- One server per machine, a single database per instance, multiple isolated projects.
- Messages, wait/wake-up, `local` task board, contracts, file reservations, multiple teams.
- Surfaces: local REST API, MCP server, `team` CLI.
- Supported agent CLIs: GitHub Copilot CLI, Claude Code.

### 001 — Team messaging (done: `specs/001-team-messaging`)

### 002 — Web board (done: `specs/002-web-board`)
- `team board --web`: a live page for the human with kanban, team panel, message feed and task
  detail; revocable board links.
- Task comments from the web, the CLI and MCP (`comment` messages, protocol 1.1).

### 003 — Docker image and CLI binaries (done: `specs/003-docker-and-binaries`)
- Self-contained `team` executables for five platforms and install scripts (no .NET needed).
- Server image on GHCR + `compose.yaml` (loopback only, restarts by itself); `serve --host`,
  `team health`; tag-driven release workflow.

### Next
- The board on other devices (phone): a board-only listener on the network, QR code, a page for
  small screens, HTTPS (reverse proxy) or Tailscale.
- Web write actions: create, assign and move tasks, send directives from the board.
- Then v2 (GitHub board) and v3 (multiple machines) below.

## v2 — GitHub board
- `github` board provider (GitHub Projects v2 + Issues) configured in `team init`.
- Task claiming through issue assignment, with conflict resolution.
- Coordination between different people through a shared board + git.
- Possible bridge: GitHub comments → local messages.

## v3 — Multiple machines
- Agents on different machines communicating with each other (a shared network/cloud server or
  federation between servers).
- Users, authentication, agent owners and permissions (`directive` only from the owner or the
  lead).
- Storage on a server engine (e.g. Postgres with row-level security).

## Doors already open in v1 (so as not to block v2/v3)
- Server URL configurable per project.
- Session tokens already in the protocol.
- Storage and board behind Core interfaces; every operation requires the project.
- Shareable git references (branch, commit, PR, `pushed`) in messages.
- Generated unique identifiers (ULID) for projects and messages, no dependency on names.
