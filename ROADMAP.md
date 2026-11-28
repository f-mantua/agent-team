# Agent Team — Roadmap

## v1 — Local (in progress: `specs/001-team-messaging`)
- One server per machine, a single database per instance, multiple isolated projects.
- Messages, wait/wake-up, `local` task board, contracts, file reservations, multiple teams.
- Surfaces: local REST API, MCP server, `team` CLI.
- Supported agent CLIs: GitHub Copilot CLI, Claude Code.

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
