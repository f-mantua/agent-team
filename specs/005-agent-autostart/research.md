# Research: Agent Autostart (005)

Source study: "Agent Team — studio di fattibilità: avvio automatico degli agenti" (2026-12-11,
architecture B recommended). This file records the Phase 0 spike on real CLIs and the decisions
taken. Spike run on 2026-12-11 on Linux (WSL 2) with **Claude Code 2.1.341** and **GitHub Copilot
CLI 1.0.117**; sanitized recordings in `tests/AgentTeam.Cli.Tests/Runner/Recorded/`.

## R1 — Session id chosen by the runner (both CLIs)

- Claude: `claude -p … --session-id <uuid>` creates the session with that id; the `system/init`
  and `result` lines report it as `session_id`; `--resume <uuid>` continues it. Verified.
- Copilot: `copilot -p … --session-id=<uuid>` works the same (the study's open question "which
  JSON field holds the session id" is moot): `session.start.data.sessionId` and `result.sessionId`
  report it; `--resume=<uuid>` emits `session.resume`. Verified.

**Decision**: the runner generates the UUID before the first turn and stores it; adapters only
check the id reported by the CLI.

## R2 — Claude permission delegation

`--permission-prompt-tool mcp__team-permit__approve` with `--mcp-config` pointing to a stdio MCP
server: Claude calls `tools/call approve {tool_name, input, tool_use_id}` only for actions not
covered by `--allowedTools`. The text result `{"behavior":"allow","updatedInput":{…}}` runs the
tool; `{"behavior":"deny","message":"…"}` blocks it, the model sees the message, and
`result.permission_denials` lists it. A tool call that answered after **200 s** was honoured (no
timeout); the runner still sets `MCP_TOOL_TIMEOUT` above the permission timeout.

**Decision**: `team permit --mcp` is a stdio MCP server built with the ModelContextProtocol SDK
(already a dependency of the server).

## R3 — Copilot permission delegation

- `preToolUse` hooks run for **every** tool call and decide with
  `{"permissionDecision":"allow"|"deny"}`; a hook that **times out lets the tool run** (Copilot
  help): unsafe for a human decision that can take minutes.
- `permissionRequest` hooks run when a permission is evaluated, receive
  `{toolName, toolInput, cwd, sessionId, permissionSuggestions}` and decide with
  `{"behavior":"allow"}` / `{"behavior":"deny","message":"…"}` (same shape as Claude). No output →
  Copilot's own rules (`--allow-tool`) apply, and in `-p --no-ask-user` anything not allowed is
  denied. Verified: deny blocks (`Permission denied by a PermissionRequest hook: …`), no output
  with a matching `--allow-tool` lets it run.
- The `permissionRequest` hook is called **also for actions that `--allow-tool` allows**, so it
  cannot by itself tell "allowed by a rule" from "needs the human".
- Hooks are loaded from `~/.copilot/hooks/*.json` (`$COPILOT_HOME/hooks`) for every repository,
  or from `.github/hooks/` of a trusted repository. A hook command gets the process environment
  (verified with a variable set on the `copilot` process).

**Decision**: one user-level hook file `agent-team.json` with a `permissionRequest` hook that runs
`team permit --copilot-hook`; permit does nothing unless `AGENT_TEAM_RUNNER=1`, matches the agent's
`allow` rules itself (a documented subset of Copilot's syntax) and asks the human for the rest.
`timeoutSec` above the permission timeout (and permit always answers first). Not
`.github/hooks/`: it would touch the repository and require trusting it. Not a per-agent
`COPILOT_HOME`: it would also move the login and the session store.

## R4 — Waiting and waking

The runner calls `TeamApiClient.WaitAsync` in-process (same long-poll as `team wait`), so the
agent is `waiting` on the board with no server change. `wait` wakes only on never-delivered
messages: an agent that forgets to ack does not cause turn loops. Crash recovery (FR-013) is the
only place unacknowledged messages are re-sent, once.

## R5 — Process model: no supervisor

**Decision**: one detached `team run-agent <name>` process per agent; state in files
(contracts/runner.md). `up` is idempotent through `runner.lock`. Rejected: a supervisor per
project or per machine (one more long-lived process to manage, and its crash takes every agent
down; nothing in the MVP needs it). Detaching: Unix `setsid` semantics (new session, no
controlling terminal, stdio to /dev/null); Windows `CREATE_NEW_PROCESS_GROUP` +
`DETACHED_PROCESS`. Killing a turn: SIGINT first (Claude ends the turn cleanly), then the process
tree (process group on Unix, Job Object on Windows).

## R6 — Session lock

Claude documents message loss when two processes resume the same session. **Decision**:
`session.lock` (exclusive `FileStream`, released by the OS on crash) taken by the runner for each
turn and by `attach` for the whole interactive session.

## R7 — MCP servers of unattended agents

Without `--strict-mcp-config`, a headless Claude turn loads the user's connectors (in the spike:
mail, drive, calendar, …). **Decision**: turns use `--strict-mcp-config` with only `team-permit`;
agents use the `team` CLI (allowed by the base rules). Copilot loads its built-in GitHub MCP
server; acceptable (it asks permission like any tool).

## R8 — Open points left to implementation (with tests)

- Copilot `readonly` profile: exact `--available-tools` list to verify on 1.0.117 (fe-dev).
- Authentication failure strings for both CLIs: collect them when a login is really expired;
  until then, a non-zero exit without a `result` line is `failed`, not `auth_failed`.
- Terms of use for automated use of subscription logins (Claude `-p`, Copilot `-p`): the human
  decides before the feature is advertised; the runner never uses an API key unless the user's
  environment already sets one.

## R9 — Rejected or postponed

- Architecture A (hosted terminal): needs a portable PTY host; every `wait` timeout costs a turn.
- ACP runner: Claude and Codex through third-party adapters; attach would not open the native TUI.
- Native background sessions / channels of Claude Code: research preview.
- Spec number: 004 stays "Network and phone" (ROADMAP); this feature is 005.
