# Error codes (shared by REST, MCP, CLI)

Format: `{ "code": "...", "message": "readable text saying what to fix", "details": {...} }`.
REST: `application/problem+json` with standard fields + `code`. MCP: tool result `isError: true`,
text content = the same JSON. CLI: `error[<code>]: <message>` on stderr; with `--json` the
JSON on stdout.

| code | HTTP | CLI exit | When |
|---|---|---|---|
| `validation_error` | 400 | 2 | invalid parameters (details: field → reason) |
| `message_too_large` | 413 | 2 | body > 64 KB / contract > 256 KB |
| `unauthorized` | 401 | 3 | missing or invalid token |
| `forbidden_project` | 403 | 3 | token from another project |
| `broadcast_forbidden` | 403 | 3 | `@all` or `@<other team>` used by a role other than `human`/`lead` |
| `directive_forbidden` | 403 | 3 | a `directive` sent by an agent other than `human` (protocol §3; server 0.2) |
| `human_only` | 403 | 3 | board/feed operation called with a token that is not the human's (since protocol 1.1, specs/002-web-board) |
| `forbidden_origin` | 403 | 3 | request addressed to a host other than loopback/the configured address, or from another web origin (DNS rebinding protection, protocol §7b; server 0.2) |
| `reserved_name` | 400 | 2 | reserved team or agent name (`all`, `human`, `lead`) |
| `not_joined` | 401 | 3 | MCP session not bound to an agent: call `join` |
| `project_not_found` | 404 | 4 | nonexistent project / no `.team/config.json` found |
| `recipient_not_found` | 404 | 4 | an address does not resolve (details: addresses) |
| `team_not_found` | 404 | 4 | |
| `agent_not_found` | 404 | 4 | |
| `task_not_found` | 404 | 4 | |
| `contract_not_found` | 404 | 4 | also a nonexistent version |
| `project_name_conflict` | 409 | 5 | project name already in use (details: `suggestion`) |
| `agent_name_conflict` | 409 | 5 | agent name already used by another role/team in the project |
| `task_already_claimed` | 409 | 5 | claim lost (details: `assignee`) |
| `invalid_transition` | 409 | 5 | task status transition not allowed |
| `version_conflict` | 409 | 5 | optimistic concurrency on tasks |
| `reservation_conflict` | 409 | 5 | details: `[{agent, patterns, expiresAt}]` |
| `wait_timeout` | 204 | 10 | no message within the timeout (not an error) |
| `server_unreachable` | — | 20 | CLI only: server unreachable; suggests `team serve` |
| `internal_error` | 500 | 1 | |

Exit code 0 = success. `wait_timeout` uses a dedicated exit code (10) so that a script or an
agent can tell "no messages" apart from an error.
