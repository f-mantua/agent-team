# Feature Specification: Agent Autostart

**Feature Branch**: `feat/005-agent-autostart`

**Created**: 2026-12-11

**Status**: Draft

**Input**: User description: "Start the whole team with one command instead of opening one CLI
session per agent by hand. Architecture B of the feasibility study (headless runner): for each
agent a `team` process waits for messages with no model involved; when messages arrive it runs the
agent's CLI headless, resuming the agent's session, with the messages as the prompt; after the
turn it waits again. The human can enter a session (`attach`), watch it (`logs`), approve
permissions from anywhere (`permit`). MVP: Claude Code and GitHub Copilot CLI. Protocol 1.1 and
the server unchanged. Strict TDD."

Study: "Agent Team — studio di fattibilità: avvio automatico degli agenti" (2026-12-11).
Spike results and decisions: [research.md](research.md).

## Context

Today every agent is a CLI session the human opens by hand, pastes a prompt into, and keeps alive.
An idle agent stays awake only if its last action was `team wait` in the background, and every
`wait` timeout (600 s) costs a model turn to restart it: up to 6 turns per hour per idle agent.
If the CLI does not resume the turn when `wait` exits, or the agent forgets to restart it, the
agent goes deaf and the team stalls.

This feature moves the waiting out of the model: a small `team` process per agent (the **runner**)
does the waiting and starts the agent's CLI only when there is work. The agent's identity, inbox,
messages and board are exactly those of today.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Start the team with one command (Priority: P1)

The human describes the team once in `.team/agents.json` (name, role, CLI, permissions, working
folder) and runs `team up`. Each agent joins and then waits, with no model running. When a message
arrives for an agent, its CLI runs one turn on the agent's own session and the agent handles the
message as it would today; then it goes back to waiting. `team stop` stops the team.

**Why this priority**: It is the feature: no manual sessions, no token spent while waiting, no
deaf agents.

**Independent Test**: With a fake CLI that records its arguments and prints recorded output,
`team up` for two agents; send a message to one; exactly one turn runs, for that agent, resuming
the same session id on the second message; `team stop --all` stops both runners.

**Acceptance Scenarios**:

1. **Given** a valid `agents.json` with two agents, **When** the human runs `team up`, **Then**
   both agents are joined, `team runners` shows both `waiting`, and `team members` shows them
   `waiting`.
2. **Given** a waiting agent, **When** a message arrives for it, **Then** within 5 s its CLI is
   started headless with the message in the prompt; during the turn the agent is `busy`; after
   the turn it is `waiting` again.
3. **Given** an agent whose first turn created session S, **When** a later message arrives,
   **Then** the CLI is started resuming S (never a new session).
4. **Given** `team up` already running for agent A, **When** the human runs `team up` again,
   **Then** A is not started twice and missing agents are started.
5. **Given** running agents, **When** the human runs `team stop --all`, **Then** each runner stops
   after the current turn (at once if waiting) and the agents become `offline` after the usual
   10 minutes; with `--now` the running turn is interrupted.
6. **Given** a CLI turn that fails, **When** it fails three times in a row, **Then** the runner
   stops in state `failed` and sends `human` a `bug` message with the last error.
7. **Given** two agents that keep answering each other, **When** an agent exceeds
   `maxTurnsPerHour`, **Then** its runner pauses (state `paused`) and tells `human`.
8. **Given** a runner that crashed during a turn, **When** it starts again, **Then** the agent's
   unacknowledged messages are handed to one recovery turn.

---

### User Story 2 - Enter a session, write, leave (Priority: P1)

The human runs `team attach dev-1`: the command waits for the current turn to end, then opens the
agent's CLI interactively on the same session. The human talks to the agent as today. When the
human leaves, the runner takes over again and handles the messages that arrived meanwhile.

**Why this priority**: Constitution VII (human in command): the human must always be able to talk
to an agent.

**Independent Test**: With the fake CLI, attach while a turn runs: attach starts only after the
turn ends; while attached no turn starts even if messages arrive; after attach exits, one turn
handles them.

**Acceptance Scenarios**:

1. **Given** a waiting agent, **When** the human runs `team attach dev-1`, **Then** the CLI opens
   interactively resuming the agent's session, with the same permission flags as the runner's
   turns, in the agent's working folder.
2. **Given** a turn in progress, **When** the human attaches, **Then** attach says it is waiting
   for the turn to end and opens the session after it; with `--now` the turn is interrupted.
3. **Given** an attached agent, **When** messages arrive, **Then** the runner starts no turn;
   `team runners` shows `attached`.
4. **Given** the human leaves the attached session, **When** messages arrived meanwhile and are
   still unacknowledged, **Then** the runner starts one turn for them.

---

### User Story 3 - Approve a permission without being in the agent's terminal (Priority: P2)

With the default `ask` profile, an action the agent's allow rules do not cover becomes a
`question` to `human` in the thread `perm-<agent>`; the human answers with `team answer <id> yes`
(or `no`) from any terminal. No answer within `permissionTimeoutMinutes` means no.

**Why this priority**: Without it, unattended agents can only work with a fixed allow list or with
all permissions, which SECURITY.md advises against.

**Independent Test**: The permit command, run as the CLI would run it (MCP stdio tool for Claude,
hook for Copilot) against the test server: an answer `yes` from `human` allows; `no`, a timeout,
or an answer from anyone other than `human` denies.

**Acceptance Scenarios**:

1. **Given** a Claude agent with profile `ask`, **When** it wants to run a command not in its
   allow list, **Then** `human` receives a question naming the agent, the tool, its arguments and
   the folder, and the command runs only after `human` answers yes.
2. **Given** a Copilot agent with profile `ask`, **When** the same happens, **Then** the same
   question is sent through the hook and the decision is applied.
3. **Given** a pending permission, **When** no answer arrives in time, **Then** the action is
   denied and the agent sees the reason "no answer from human in N minutes".
4. **Given** a pending permission, **When** an agent (not `human`) answers the question, **Then**
   the answer is ignored and the permission stays pending.
5. **Given** a pending permission, **When** `team runners` is run, **Then** the agent shows
   `permission` with the question id.

---

### User Story 4 - See state and logs (Priority: P2)

`team runners` lists each runner: state, CLI and version, session id, last turn, turns in the last
hour, pending permission. `team logs dev-1 [-f]` shows the runner's events and the CLI's output
of each turn as readable lines (tool calls, assistant text, result and cost), following the
current turn with `-f`. `team doctor` checks the CLIs before starting.

**Why this priority**: Unattended agents need to be observable; it does not change what they do.

**Independent Test**: After a turn with recorded Claude and Copilot output, `team logs` prints
the expected readable lines; `team runners --json` matches the state file; `team doctor` with a
fake PATH reports found, missing and too-old CLIs.

**Acceptance Scenarios**:

1. **Given** a finished turn, **When** the human runs `team logs dev-1`, **Then** they see the
   turn's start, each tool call on one line, the final answer and the cost (where the CLI reports
   it).
2. **Given** a turn in progress, **When** the human runs `team logs dev-1 -f`, **Then** new lines
   appear while the turn runs, and the command keeps following until Ctrl+C.
3. **Given** `claude` is installed and `copilot` is not, **When** the human runs `team doctor`,
   **Then** it reports claude with its version, copilot missing, and which agents of
   `agents.json` cannot start.

---

### User Story 5 - A mixed team (Priority: P3)

`agents.json` lists Claude and Copilot agents together; each runner uses its CLI's adapter.

**Independent Test**: E2E with the fake CLI acting as `claude` for one agent and as `copilot` for
another: the dev ↔ tester scenario of 001 completes through runners only.

### Edge Cases

- `agents.json` invalid (unknown CLI, duplicate name, reserved name, missing role, `trusted`
  without `acceptRisk`): `team up` starts nothing and names the field.
- The CLI is missing or below the adapter's minimum version: that agent does not start, the
  others do; `team runners` shows `failed` with the reason.
- Authentication error in a turn (expired login): state `failed` at once (no retries), `bug`
  message to `human` saying which CLI to log in again.
- The server is unreachable: the runner retries with backoff and shows `server_unreachable`; it
  does not start turns.
- `team up` run from inside an agent session (`TEAM_AGENT` or `AGENT_TEAM_RUNNER` set): refused,
  like `serve`.
- The runner process is killed: the agent's session lock is released by the operating system;
  `team up` starts it again; the recovery turn applies.
- A message arrives during a turn: it does not start a second turn in parallel; it is handled by
  the next turn (it wakes the runner when the turn ends).
- The agent does not acknowledge the messages it handled: they do not start new turns (`wait`
  wakes only on never-delivered messages); only a recovery after a crash re-sends them, once.
- A `directive` arrives: it starts a turn like any message; the prompt lists directives first.
- A human `claude --resume <id>` opened by hand outside `attach`: not prevented; documented as
  unsupported (two processes on one session can lose messages).

## Requirements *(mandatory)*

### Configuration

- **FR-001**: `.team/agents.json` (committable, no secrets) MUST describe the team: `version` (1),
  `defaults` and `agents[]` with `name`, `role`, `team?`, `cli` (`claude` | `copilot`),
  `model?`, `workdir?`, `permissions?` (`ask` | `edits` | `readonly` | `trusted`), `allow?[]`,
  `deny?[]`, `acceptRisk?`, `maxTurnsPerHour?`. Schema: [contracts/agents-file.md](contracts/agents-file.md).
- **FR-002**: Validation MUST reject the whole file with `validation_error` naming the field
  (`agents[1].cli`) for: unknown version, unknown CLI or profile, duplicate or invalid name,
  reserved name (`all`, `human`, `lead`), missing role, `trusted` without `acceptRisk: true`,
  `workdir` that does not exist.
- **FR-003**: `allow` and `deny` MUST be passed to the CLI verbatim, in the CLI's own syntax; the
  runner MUST always add the rules needed to run `team` commands.

### Runner

- **FR-004**: `team run-agent <name>` MUST run one agent's runner in the foreground; `team up`
  MUST start one detached `run-agent` process per agent not already running, and return.
- **FR-005**: At most one runner per (project, agent) MUST run on a machine, enforced by an
  operating-system file lock that is released when the process dies.
- **FR-006**: The runner MUST join (or resume) the agent with its CLI kind, then wait for messages
  in-process (same long-poll as `team wait`), without starting the CLI.
- **FR-007**: When messages arrive the runner MUST set the agent `busy`, run exactly one headless
  turn of the agent's CLI resuming the agent's session with the messages in the prompt (prompt
  formats: [contracts/runner.md](contracts/runner.md)), then set it `idle` and wait again.
- **FR-008**: The first turn MUST create the session with an id the runner chooses
  (`--session-id`, both CLIs) and store it; every later turn and `attach` MUST resume it.
- **FR-009**: The CLI's environment MUST contain `TEAM_AGENT=<name>` and `AGENT_TEAM_RUNNER=1`.
- **FR-010**: A failed turn (exit code ≠ 0, or a session id different from the runner's) MUST be
  retried with the same messages plus those that arrived meanwhile: after 30 s on the first
  failure, after 2 min on the second; the third consecutive failure, or at once an authentication
  error, MUST stop the runner in state `failed` and send `human` a `bug` message. A successful
  turn resets the count. An unreachable server is retried after 30 s, 2 min, then every 8 min.
- **FR-011**: A runner MUST NOT start more than `maxTurnsPerHour` turns (default 20) in any 60
  minutes; when the limit is reached it MUST pause, tell `human` once, and resume when the window
  allows.
- **FR-012**: A turn MUST be stopped after `turnTimeoutMinutes` (default 60), counting as a failure.
- **FR-013**: When it starts after a crash during a turn, the runner MUST hand the agent's
  unacknowledged messages to one recovery turn before waiting.
- **FR-014**: `team stop [name…|--all]` MUST stop runners after the current turn (at once when
  waiting); `--now` MUST interrupt the turn (SIGINT, then the process tree); `team restart <name>`
  = stop + start on the same session.
- **FR-015**: `team up`, `run-agent`, `stop` and `restart` MUST refuse to start when `TEAM_AGENT` or
  `AGENT_TEAM_RUNNER` is set in their environment.
- **FR-016**: The runner's state, session id, lock and log MUST live in
  `~/.agent-team/runners/<projectId>/<agent>/` (formats: [contracts/runner.md](contracts/runner.md));
  nothing changes on the server.

### Human access

- **FR-017**: `team attach <name> [--now]` MUST take the agent's session lock (waiting for the
  current turn, or interrupting it with `--now`), open the CLI interactively on the agent's
  session with the same flags and environment as a turn, and release the lock on exit.
- **FR-018**: `team runners [--json]` MUST list, per agent of `agents.json`: runner state
  (`starting`, `waiting`, `running`, `permission`, `attached`, `paused`, `stopped`, `failed`),
  CLI and version, session id, last turn time and result, turns in the last hour, pending
  permission question id, last error.
- **FR-019**: `team logs <name> [-f] [--raw]` MUST print the runner's events and each turn's CLI
  output as one readable line per event (adapter-specific), following with `-f`; `--raw` prints
  the recorded JSON lines.
- **FR-020**: `team doctor` MUST report, per supported CLI, whether it is on PATH and its version
  against the adapter's minimum, and per agent whether it can start (on Windows, `pwsh` for
  Copilot).

### Permissions

- **FR-021**: Each profile MUST map to explicit CLI flags on every turn (table in
  [contracts/adapters.md](contracts/adapters.md)); no profile is implicit; `trusted` MUST be
  printed as a warning by `team up` every time.
- **FR-022**: For `ask` and `edits`, actions outside the allow rules MUST go to `team permit`:
  Claude through `--permission-prompt-tool` (MCP stdio server `team permit --mcp`), Copilot through
  a `permissionRequest` hook (not `preToolUse`: a timed-out preToolUse hook lets the tool run, research R3) (`team permit --copilot-hook`). Contract: [contracts/permit.md](contracts/permit.md).
- **FR-023**: `team permit` MUST send `human` a `question` in thread `perm-<agent>` and allow only
  when an `answer` to that question **from `human`** says yes (`yes`, `y`, `si`, `sì`, `allow`,
  case-insensitive); any other answer, an answer from another agent, or no answer within
  `permissionTimeoutMinutes` (default 15) MUST deny with a reason.
- **FR-024**: The Copilot hook MUST answer before its own timeout (a timed-out Copilot hook lets
  the tool run): the hook timeout is `permissionTimeoutMinutes` + 1 minute, and permit denies at
  `permissionTimeoutMinutes`.
- **FR-025**: The Copilot hook file MUST be installed by `team up` in the Copilot user hooks folder
  (`$COPILOT_HOME/hooks` or `~/.copilot/hooks`) and MUST do nothing (no output, exit 0) when
  `AGENT_TEAM_RUNNER` is not set, so sessions not started by a runner are unaffected.

### Agents' instructions

- **FR-026**: The `TEAM.md` template MUST gain a section "If you are managed by `team up`"
  (active when `AGENT_TEAM_RUNNER=1`): do not start `team wait`, acknowledge the messages you
  handled, end your turn when done; ask `human` via a question if blocked.

### Key Entities

- **AgentSpec**: one entry of `agents.json`, after defaults are applied.
- **RunnerState**: the runner's state file (state, pid, session id, counters, last error).
- **Turn**: one headless CLI run: prompt, arguments, start/end, exit code, outcome.
- **PermissionRequest**: a `question` to `human` in `perm-<agent>` and its verdict.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: An idle team of 4 agents started with `team up` spends zero model turns per hour
  (today: up to 24).
- **SC-002**: A message to a waiting agent starts its turn within 5 s (fake CLI, local server).
- **SC-003**: From a written `agents.json`, starting a team of 4 agents takes one command and
  under 10 s until all are `waiting`.
- **SC-004**: The 001 dev ↔ tester scenario completes end-to-end through two runners with no human
  action.
- **SC-005**: 100% of turns run with explicit permission flags, visible in `team logs --raw`.
- **SC-006**: No turn starts for an agent while it is attached (E2E test).

## Out of scope

- Codex, Gemini and Antigravity adapters (phase 3); `gemini` in `CliKind`.
- Activity on the board (`POST agents/{name}/activity`) and runner state in agent DTOs (phase 2).
- Native background sessions or channels of Claude Code (preview features).
- A runner on another machine than the server's (v3).
