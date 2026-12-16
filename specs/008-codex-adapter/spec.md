# Feature Specification: Codex Runner Adapter

**Feature Branch**: `feat/008-codex-adapter`

**Created**: 2026-12-17

**Status**: Draft

**Input**: User description: "Codex CLI adapter for the 005 runners, so an agent in agents.json can
have `"cli": "codex"` and be started by `team up` / `restart` / `attach` like claude and copilot.
The human subscribed to Codex and wants the tester and the reviewer on Codex, with a model and a
reasoning effort per agent. Level 1: headless turns, sessions resumed, permission profiles mapped
to Codex's own protection, commands needing approval refused. Level 2: permission questions to the
human like claude/copilot. Fake CLI emulates Codex for tests. Docs: moving an agent from claude to
codex."

## Context

The protocol is CLI-agnostic: any CLI that can run `team` commands or use the MCP server can join a
team, and Codex already can (`cliKind codex`). What only Claude Code and Copilot CLI have today is
the **runner** (005): the process that keeps an agent waiting at no cost, starts its CLI for one
turn when messages arrive, resumes its session, asks the human about permissions, lets the human
attach, and shows readable logs. Each CLI needs an adapter for that; Codex was planned for phase 3.

Since 2026-12-17 the team's tester and reviewer are manual Codex sessions opened by the human: they
work, but nobody restarts them, they stay awake by polling (one model call per minute while idle),
and they cannot be attached or listed with `team runners`. This feature makes Codex a first-class
runner CLI.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Run an agent on Codex with `team up` (Priority: P1)

The human sets `"cli": "codex"` (with a model and a reasoning effort) for an agent in
`.team/agents.json` and runs `team up`. The agent joins as a Codex agent and waits at no cost; when
a message arrives, Codex runs one turn on the agent's own session, the agent handles the message as
it does today, and goes back to waiting. `team runners`, `team logs`, `team stop` and
`team restart` work as for the other CLIs.

**Why this priority**: it is the feature: the tester and the reviewer run on Codex unattended.

**Independent Test**: with a fake Codex that records its arguments and prints recorded Codex
output, `team up` an agent with `"cli": "codex"`; send it two messages: two turns run, the second
resumes the session created by the first, with the configured model and reasoning effort; `team
logs` shows readable lines; `team stop` stops it.

**Acceptance Scenarios**:

1. **Given** an agent with `"cli": "codex"`, a model and a reasoning effort, **When** the human runs
   `team up`, **Then** the agent is joined with CLI kind `codex`, `team runners` shows it `waiting`
   with the Codex version, and no model runs while it waits.
2. **Given** a waiting Codex agent, **When** a message arrives, **Then** within 5 s Codex runs one
   headless turn with the message in the prompt, using the agent's model and reasoning effort.
3. **Given** a Codex agent whose first turn created session S, **When** a later message arrives,
   **Then** the turn resumes S, never a new session.
4. **Given** a Codex turn, **When** it ends, **Then** `team runners` shows its outcome and, when
   Codex reports it, its usage (tokens or cost), and `team logs` shows one readable line per event
   (text, command run, tool call, result, error), as for the other CLIs.
5. **Given** a Codex agent, **When** the human runs `team stop`, `team stop --now` or `team
   restart`, **Then** the behaviour is the same as for the other CLIs (wait for the turn, interrupt
   it, start again on the same session).
6. **Given** an installed Codex older than the supported minimum, or not logged in, **When** the
   human runs `team up` or `team doctor`, **Then** the agent is refused with the same kind of
   message as for the other CLIs (version too old / not authenticated), before any turn.

---

### User Story 2 - Permission profiles keep their meaning on Codex (Priority: P1)

The human uses the same permission profiles (`readonly`, `ask`, `edits`, `trusted`) and the same
allow/deny lists for a Codex agent as for a Claude agent. Each profile gives the Codex agent the
same practical limits: a `readonly` reviewer cannot change files; an `edits` tester can change
files only in its working folder and run the commands its allow list names; `trusted` needs the
explicit risk acceptance. At this level, a command that would need the human's approval is refused,
and the refusal is visible in the logs and in the turn's outcome.

**Why this priority**: a reviewer that can edit files, or a tester that can run anything, would
break the human's control over the team (constitution VII).

**Independent Test**: with the fake Codex, start one `readonly` and one `edits` agent and check the
protection each turn is started with; give the `edits` agent an allow list and check it reaches
Codex as rules; give it a rule Codex cannot express and check `team up` refuses `agents.json`
naming the field.

**Acceptance Scenarios**:

1. **Given** a `readonly` Codex agent, **Then** its turns cannot write files or run commands that
   change anything; reading and `team` commands still work.
2. **Given** an `edits` Codex agent, **Then** it can change files only inside its working folder and
   run the commands in its allow list (plus the `team` CLI); other commands are refused.
3. **Given** a `trusted` Codex agent without `acceptRisk: true`, **Then** `agents.json` is refused;
   with it, the agent runs without Codex's protection, deny rules still applied.
4. **Given** an allow or deny rule that cannot be expressed for Codex, **Then** `team up` refuses
   `agents.json` with the field and the reason, before starting anything.
5. **Given** an `ask` or `edits` Codex agent at this level, **When** Codex would need an approval,
   **Then** the action is refused (never silently allowed), the log line says so, and the turn's
   outcome lists the refusal like the other CLIs' permission denials.
6. **Given** the wider-permissions check of `team up`/`restart` (005), **Then** it applies to Codex
   agents unchanged.

---

### User Story 3 - Answer Codex permission questions like the others (Priority: P2)

When a Codex agent needs an action its rules do not allow, the human gets the same permission
question as from a Claude or Copilot agent (`team answer <id> yes|no`, or the console of 006); yes
lets the action run, no refuses it, no answer before the timeout refuses it and the agent is told.
If this way of driving Codex is not available on the installed version, the agent falls back to
User Story 2's behaviour and `team doctor` says so.

**Why this priority**: it makes `ask`/`edits` on Codex as practical as on Claude; User Stories 1–2
already make Codex usable for the tester and the reviewer.

**Independent Test**: with the fake Codex emulating an approval request, a turn of an `edits` agent
asks for a command outside its rules: the human receives a permission question naming the agent,
the command and the folder; `yes` lets the fake Codex run it; a second request answered `no` is
refused; a third left unanswered expires as for the other CLIs.

**Acceptance Scenarios**:

1. **Given** a Codex agent at this level, **When** Codex asks to run a command outside the agent's
   rules, **Then** the human receives one permission question with the same format and rules as
   `team permit` (one line, escaped, timeout `permissionTimeoutMinutes`).
2. **Given** that question, **When** the human answers yes or no, **Then** Codex runs or refuses
   the action and the turn continues.
3. **Given** no answer before the timeout, **Then** the action is refused and the question is marked
   expired, exactly as for the other CLIs (`permission.json`, expired list).
4. **Given** the installed Codex does not support this mode, **Then** turns use User Story 2's
   behaviour, and `team doctor` and `team runners` show which mode each Codex agent uses.

---

### User Story 4 - Attach to a Codex agent and move agents to Codex (Priority: P3)

The human attaches to a Codex agent's session (`team attach`) and works in it as in any Codex
session, with the runner paused, as for the other CLIs. Moving an existing agent from Claude to
Codex is documented: change `cli` and the model in `agents.json`, `team restart <agent>`; the agent
keeps its name, inbox and tasks and starts a new session.

**Why this priority**: useful, but the team works without it.

**Independent Test**: `team attach` on a Codex agent with a session starts the interactive Codex
on that session with the agent's protection; after it exits the runner resumes; changing an
agent's `cli` from `claude` to `codex` and restarting starts a new Codex session and keeps the
agent's inbox.

**Acceptance Scenarios**:

1. **Given** a Codex agent with a session, **When** the human runs `team attach <agent>`, **Then**
   Codex opens on that session with the agent's protection and model, and the 005 attach rules apply
   (session lock, wait or interrupt, runner paused).
2. **Given** an agent whose `cli` changed from `claude` to `codex`, **When** the human runs `team
   restart <agent>`, **Then** a new Codex session is created (the Claude session is never reused),
   the inbox and tasks are unchanged, and the change is reported as a session reset.
3. **Given** the README, **Then** it explains the move and the recommended models per role.

---

### Edge Cases

- Codex is not installed, too old, or not logged in: refused at `team up` / `doctor` with the same
  kind of message as for the other CLIs.
- Codex's output format changes in a newer version: unknown events are kept in the raw log and shown
  as a generic line; the turn's outcome still comes from the process exit and the final event.
- A turn is interrupted before Codex reported its session: the next turn must not fail forever on
  "session already exists" (the 005/T-21 lesson); the session is recorded as soon as Codex reports
  it.
- The user's own Codex configuration (other MCP servers, connectors, default model, approval
  settings) must not leak into unattended agents beyond what the agent's profile grants.
- Instructions: Codex reads its own instruction file name, not `TEAM.md`; the agent must still get
  the team instructions without a committed file changing for everyone.
- The agent-team MCP server and the `team` CLI must be reachable from inside Codex's protection
  (the server is on the loopback address).
- A permission question arrives while the human is attached to the same agent: same rules as 005.
- Two Codex agents on the same machine share the user's Codex login and configuration folder:
  their sessions and settings must not interfere.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: `agents.json` MUST accept `"cli": "codex"` with the existing fields, and a per-agent
  reasoning effort for CLIs that support one (validated: one of the values the CLI accepts).
- **FR-002**: The runner MUST start one headless Codex turn per batch of messages, with the agent's
  model and reasoning effort, the batch in the prompt, and the agent's working folder.
- **FR-003**: The first turn MUST create the agent's session and later turns MUST resume it; the
  session MUST be recorded as soon as Codex reports it.
- **FR-004**: The runner MUST derive the turn's outcome (ok, failed, interrupted, auth failure),
  usage when reported, and permission refusals from Codex's output, and `team logs` MUST show one
  readable line per Codex event, escaped as for the other CLIs.
- **FR-005**: Each permission profile MUST map to Codex's protection so that `readonly` cannot
  change anything, `edits` can change only the working folder, `ask` changes nothing without
  approval, and `trusted` requires `acceptRisk` (deny rules always applied).
- **FR-006**: Allow and deny rules MUST be translated to Codex rules where expressible; a rule that
  cannot be expressed MUST make `agents.json` invalid, naming the field.
- **FR-007**: Every Codex agent MUST be able to use the `team` CLI and the agent-team MCP server
  from inside its protection, and nothing else from the user's Codex configuration unless the
  agent's profile allows it.
- **FR-008**: Every Codex agent MUST receive the team instructions (as `TEAM.md` gives them to the
  other CLIs) without committing a new file to the project.
- **FR-009**: `team doctor` and `team up` MUST check Codex's presence, minimum version and login,
  with the same messages and exit codes as for the other CLIs.
- **FR-010**: `team stop`, `stop --now`, `restart` and `attach` MUST work for Codex agents with the
  005 rules.
- **FR-011**: At level 2, Codex's approval requests MUST become `team permit`-style questions to
  the human with the same format, timeout, expiry and recording; when level 2 is unavailable the
  agent MUST fall back to level 1 and `team doctor` / `team runners` MUST show the mode.
- **FR-012**: Changing an agent's `cli` MUST start a new session on the next start (never reuse a
  session of another CLI), keeping the agent's identity, inbox and tasks.
- **FR-013**: The fake CLI used by the tests MUST emulate Codex's headless output and, for level 2,
  its approval requests, so every scenario runs without a real Codex.
- **FR-014**: The protocol, the server and the other adapters MUST stay unchanged.

### Key Entities

- **Agent entry** (`agents.json`): gains `cli: codex` and a reasoning effort; all other fields as in
  005.
- **Codex session**: the conversation Codex keeps for an agent; created on the first turn, resumed
  afterwards, recorded in the runner state like the other CLIs' sessions.
- **Codex protection**: the combination of Codex's own sandbox and command rules that a permission
  profile and allow/deny lists map to.
- **Permission mode** (per Codex agent): `refuse` (level 1) or `ask human` (level 2), shown by
  `doctor` and `runners`.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: The tester and the reviewer run on Codex with `team up` and no manual session, and an
  idle Codex agent uses no model calls while waiting (compared with about 60 per hour for today's
  manual Codex sessions).
- **SC-002**: A message to a waiting Codex agent starts its turn within 5 seconds, as for the other
  CLIs.
- **SC-003**: Across 20 consecutive turns, every turn after the first resumes the same Codex session.
- **SC-004**: A `readonly` Codex agent changes no file in 100% of the test scenarios that try to; an
  `edits` agent changes no file outside its working folder.
- **SC-005**: At level 2, a permission question from a Codex agent reaches the human within 5
  seconds and an answer takes effect within 5 seconds, as for the other CLIs.
- **SC-006**: Moving an agent from Claude to Codex takes one edit of `agents.json` and one command.

## Assumptions

- Codex CLI 0.178 is installed and logged in on the human's machine; the minimum supported version
  is fixed in planning after a spike on the real CLI (headless output, session resume, protection,
  approval requests).
- Model names and reasoning efforts are those of the installed Codex's own catalog; the
  recommendation for this team (reviewer: the most capable model with high effort; tester: the
  fast coding model with medium effort) is documentation, not code.
- Level 2 relies on a Codex mode that is marked experimental; it ships only if the spike shows it
  works reliably, otherwise level 2 moves to a later feature and this one delivers User Stories 1, 2
  and 4.
- Codex cloud tasks and Codex's own multi-agent features are out of scope.
- The manual Codex sessions of today keep working; once this feature is in, the tester and the
  reviewer move back into `agents.json` with `"cli": "codex"`.
