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
- Terms of use: see R10.

## R10 — Terms of use (read 2026-12-11)

- Anthropic, [Claude Code legal and compliance](https://code.claude.com/docs/en/legal-and-compliance):
  nothing prevents "an end user from signing in to the unmodified Claude Code binary with their own
  Claude subscription"; OAuth is "designed to support ordinary use of Claude Code"; third parties may
  not "route requests through Free, Pro, Max, or Ultra plan credentials on behalf of their users" nor
  "collect, store, or intermediate Claude.ai credentials or session tokens"; "The Claude Code binary
  must not be modified"; "Advertised usage limits for Pro, Max, and Ultra plans assume ordinary,
  individual usage of Claude Code and the Agent SDK". Headless `-p` and scripting are not addressed.
- GitHub, [Running Copilot CLI programmatically](https://docs.github.com/en/copilot/how-tos/copilot-cli/automate-copilot-cli/run-cli-programmatically):
  the CLI can be used "programmatically in scripts, CI/CD pipelines, and automation workflows";
  [GitHub Terms of Service](https://docs.github.com/en/site-policy/github-terms/github-terms-of-service)
  B.3: "Your login may only be used by one person"; Copilot is governed by section J (no clause on
  scripted use).

**Decision** (design rules that keep Agent Team on the allowed side; docs in T090):
- Agent Team runs the user's **unmodified** `claude` / `copilot` binaries, on the user's machine,
  logged in by the user; it never reads, stores, copies or forwards CLI credentials or tokens, and
  never offers a login of its own.
- One human per installation: the runners act for the human who logged in (no sharing of a
  subscription between people).
- Volume: an unattended team can exceed "ordinary, individual usage" of a consumer plan.
  `maxTurnsPerHour` (default 20) is the brake; the README says so and points heavy or shared use
  to API keys or business plans (Claude: Team/Enterprise or Console; Copilot: Business/Enterprise).
- Unresolved by the terms: whether Anthropic counts a personal wrapper of `claude -p` as
  "ordinary" use. Stated as such in the README, not claimed as approved.

## R9 — Rejected or postponed

- Architecture A (hosted terminal): needs a portable PTY host; every `wait` timeout costs a turn.
- ACP runner: Claude and Codex through third-party adapters; attach would not open the native TUI.
- Native background sessions / channels of Claude Code: research preview.
- Spec number: 004 stays "Network and phone" (ROADMAP); this feature is 005.
