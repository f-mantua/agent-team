# Feature Specification: Team Console

**Feature Branch**: `feat/006-team-console`

**Created**: 2026-12-12

**Status**: Draft

**Input**: User description: "An interactive terminal application (`team console`) for the human to
monitor and drive agent teams, multi-project from day one. Builds on the 005 runners and the existing
server. Projects list and switch, an all-projects overview; per project: agents with runner state,
task board, live feed; permission questions answered with a key; agent detail with live log and
attach; shortcuts and a command palette with the CLI grammar; add agents from predefined or custom
profiles (worktree, agents.json, runner); add tasks. Non-goals: side-by-side live CLI panes (later:
herdr backend), web board changes beyond a project switcher, network access. Refuses to run inside
an agent session. Web board gets a project switcher."

## User Scenarios & Testing *(mandatory)*

### User Story 1 - See every team at a glance and answer permission questions (Priority: P1)

The human runs agent teams in several projects. They open one terminal application and see, for
every project they own, which agents are working, waiting, blocked on a permission question,
paused or failed. A permission question from any project is highlighted; the human reads it and
answers yes or no with one key, without leaving the screen or typing an id.

**Why this priority**: answering permission questions is today the slowest step (find the id, type
`team answer`), and an unanswered question stops an agent until it times out. Seeing every team in
one place is the reason to open the console at all.

**Independent Test**: with two projects, each with a runner waiting on a permission question,
open the console: both questions are listed with their project and agent; answering one with `y`
lets that agent's action run, the other agent stays waiting.

**Acceptance Scenarios**:

1. **Given** two projects with runners, **When** the human opens the console, **Then** an
   all-projects overview lists each project with its agents and their state (waiting, running,
   permission, attached, paused, failed, stopped) within 2 seconds.
2. **Given** an agent waiting on a permission question, **When** the human selects it and presses
   `y`, **Then** the answer is sent as `human` exactly as `team answer <id> yes` would, and the
   question disappears from the pending list.
3. **Given** a permission question shown in the console, **When** it expires or is answered from
   another terminal, **Then** the console stops offering it within 2 seconds and an answer key on
   it does nothing.
4. **Given** the console is started inside an agent session, **Then** it refuses to start with
   the same message as `team up`.

---

### User Story 2 - Follow one project and one agent closely (Priority: P1)

The human switches to one project and sees its agents, what the selected one is doing and, on request, the live
message feed. They select an agent and see what it is doing as readable lines (as `team logs -f`).
Pressing `a` takes them into the agent's own CLI session full screen; when they leave the CLI
they are back in the console where they were.

**Why this priority**: monitoring and stepping into an agent is the second reason to have a
console instead of several terminals.

**Independent Test**: one project with a running agent: open its detail, the log grows while the
turn runs; press `a`, the agent's CLI opens on its session and the runner pauses; quit the CLI,
the console is back on the same agent and the runner resumes.

**Acceptance Scenarios**:

1. **Given** a project, **When** the human switches to it, **Then** they see its agents with their current
   task, and the selected one's activity and messages, all updating live (the board is on the web, T-41).
2. **Given** an agent detail, **When** the agent's runner writes to its log, **Then** the new
   lines appear within 1 second.
3. **Given** an agent with a session, **When** the human presses `a` on it, **Then** the console
   hands the terminal to the agent's CLI on that session with the same rules as `team attach`
   (wait for the turn, or interrupt it after confirmation), and returns to the same view when the
   CLI exits.
4. **Given** an agent with no session yet, **When** the human presses `a`, **Then** the console
   explains why it cannot attach (same text as `team attach`).

---

### User Story 3 - Act on the team without leaving the console (Priority: P2)

The human starts, stops or restarts agents, sends a message or a directive, and adds a task to the
backlog, with keyboard shortcuts for the common actions and a command palette that accepts the
same commands as the `team` CLI (for example `task add "Login" --assign dev-1`).

**Why this priority**: the console becomes the place to drive the team, not only to watch it.

**Independent Test**: in the palette type `task add "Login form" --assign dev-1`: the task appears
in todo for dev-1 and dev-1's runner starts a turn; press the stop shortcut on an agent: it stops
after its turn as with `team stop`.

**Acceptance Scenarios**:

1. **Given** the palette, **When** the human types a valid `team` command, **Then** it runs as
   `human` in the selected project and its result or error is shown; any `--project`, `--server`
   or `--as` option is rejected (the selected project and `human` are implied).
2. **Given** the palette, **When** the human types a command that is not allowed in the console
   (`serve`, `run-agent`, `permit`, `console`, `attach` is reached with `a`), **Then** it explains
   that it is not available there.
3. **Given** an agent, **When** the human uses the start, stop, stop-now or restart shortcut,
   **Then** the effect and the confirmation prompts are the same as the matching command
   (including the wider-permissions confirmation of `up` and `restart`).

---

### User Story 4 - Add an agent from a profile (Priority: P2)

The human adds a tester to a project by choosing a profile: the console asks for the agent name,
proposes a working folder (a new git worktree beside the project), shows the permissions the
profile grants, and on confirmation creates the worktree, adds the agent to the team file and
starts its runner. The human can also save their own profiles.

**Why this priority**: setting up agents is today manual (worktree, copy files, edit
`agents.json`, `team up`) and error-prone.

**Independent Test**: choose the built-in "tester" profile with name `tester-2`: a worktree
`../<project>-tester-2` exists on a new branch, `agents.json` has the entry with the profile's
role, CLI and permissions, and `team runners` shows `tester-2 waiting`; its first turn receives
the profile's starting prompt.

**Acceptance Scenarios**:

1. **Given** the built-in profiles (dev, tester, reviewer, lead), **When** the human picks one,
   **Then** they see role, CLI, permission profile, allow/deny rules and starting prompt before
   confirming.
2. **Given** a profile granting `edits` or `trusted`, **When** the agent is added, **Then** the
   human must confirm the permissions explicitly (and `trusted` keeps its `acceptRisk` rule).
3. **Given** a name already used in the project, or a folder that exists, **Then** the console
   refuses with the reason before changing anything.
4. **Given** a custom profile saved by the human, **When** they add an agent later, **Then** it is
   offered beside the built-in ones; built-in profiles cannot be overwritten.
5. **Given** a failure in the middle (worktree created, runner fails to start), **Then** the
   console reports what was done and what was not; nothing is left half-written in `agents.json`.

---

### User Story 5 - Switch projects on the web board (Priority: P3)

On the web board the human switches between the projects they own without opening a new link.

**Why this priority**: the web board stays the read-mostly view for people who prefer a browser;
switching projects there is the only change it needs for multi-project use.

**Independent Test**: open the board for project A, pick project B in the switcher: the board shows
B's kanban, team and feed; B is listed only because the human holds its human token.

**Acceptance Scenarios**:

1. **Given** the human holds human tokens for projects A and B, **When** they open the board,
   **Then** the switcher lists A and B and nothing else.
2. **Given** a board link for one project, **When** someone without the other projects' tokens
   opens it, **Then** the switcher lists only that project.

---

### Edge Cases

- A project's server is unreachable: the project shows as offline with its last known state; the
  other projects keep working; it reconnects by itself.
- A project folder was moved or deleted: it is listed by name with "folder not found" and can be
  forgotten from the console.
- The terminal is too small: the console shows a single-column layout or a "terminal too small"
  notice; it never crashes.
- The terminal is resized during an attach: the CLI gets the new size; the console redraws on return.
- An agent's runner dies while the console shows it: the state becomes "stopped (runner gone)" as in
  `team runners`.
- Two consoles are open at once: both work; an answer given in one disappears from the other.
- The agent's CLI crashes during an attach: the console comes back and shows the exit code.
- A permission question body is long or contains control or invisible characters: shown exactly as
  `team permit` formats it (one line, escaped), never interpreted by the terminal.
- Hundreds of messages per minute: the feed keeps up or shows "N more" without blocking input.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: `team console` MUST list every project for which the human holds a human token on
  this computer, with its name, its folder and the state of its server.
- **FR-002**: The console MUST offer an all-projects overview showing, per project, each agent and
  its runner state, and the pending permission questions of all projects.
- **FR-003**: The human MUST be able to switch to one project with a key or by picking it from a
  list.
- **FR-004**: The console MUST show a project's agents (state, current task, CLI; in the agent view last turn,
  estimated API cost labelled as an estimate, queued messages) and, as a view of its own, the live message feed (T-41).
- **FR-005**: Pending permission questions MUST be highlighted and answerable with yes/no keys; the
  answer MUST be sent as `human` with the same rules as `team answer`; a question that is no longer
  pending MUST NOT be answerable.
- **FR-006**: The agent detail MUST show the agent's readable log live, as `team logs -f` does, and
  the raw view on request.
- **FR-007**: `a` on an agent (never Enter, T-41) MUST attach to its CLI session with the rules of `team attach`
  (session lock, wait or interrupt after confirmation, runner paused), and MUST return to the same
  view when the CLI exits.
- **FR-008**: The console MUST offer shortcuts for start, stop, stop now, restart, send message,
  send directive, add task, and help listing every shortcut.
- **FR-009**: The command palette MUST accept the `team` CLI grammar, run commands as `human` in the
  selected project, show their output or error, and keep a history of the session's commands.
- **FR-010**: The palette MUST reject `--project`, `--server` and `--as`, and the commands `serve`,
  `run-agent`, `permit`, `console` and `attach` (attach is reached with `a`).
- **FR-011**: Starting, stopping and restarting from the console MUST behave as `team up`, `stop`
  and `restart`, including the wider-permissions confirmation.
- **FR-012**: The console MUST provide built-in agent profiles dev, tester, reviewer and lead, each
  with role, CLI, permission profile, allow/deny rules, limits and a starting prompt.
- **FR-013**: Adding an agent from a profile MUST: validate the name and the folder, create a git
  worktree on a new branch beside the project (or use an existing folder the human picks), copy the
  project's local Agent Team files into it, add the entry to `agents.json` atomically, start its
  runner, and send it the profile's starting prompt as its first message.
- **FR-014**: The human MUST be able to create, edit and delete custom profiles, stored on their
  computer (not in any project); built-in profiles MUST be read-only.
- **FR-015**: Profiles granting more than `ask` MUST require explicit confirmation when an agent is
  added; `trusted` MUST keep requiring `acceptRisk`.
- **FR-016**: The console MUST refuse to start inside an agent session, as `team up` does.
- **FR-017**: The console MUST keep working when one project's server is unreachable, showing that
  project offline and reconnecting by itself.
- **FR-018**: Every text that comes from agents or messages MUST be shown as text: control,
  escape and invisible characters MUST NOT reach the terminal unescaped.
- **FR-019**: The web board MUST offer a project switcher listing only the projects whose human
  token the human holds on this computer.
- **FR-020**: Everything the console does MUST also be possible with the `team` CLI; the console
  adds no server operation of its own.

### Key Entities

- **Known project**: a project the human holds a human token for: id, name, folder, server, state
  (online, offline, folder not found).
- **Agent profile**: name, built-in or custom, role, CLI, model, permission profile, allow/deny
  rules, limits (turns per hour, timeouts), starting prompt.
- **Pending permission question**: project, agent, question id, the one-line request as `team
  permit` wrote it, asked at, expires at.
- **Runner view**: project, agent, state, last turn (outcome, time, estimated cost), queued
  messages, session (yes/no).

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: The human can answer a pending permission question from any project in under 5
  seconds after opening the console, without typing an id.
- **SC-002**: State changes of agents (new turn, permission question, failure) appear in the console
  within 2 seconds.
- **SC-003**: Adding an agent from a built-in profile takes under 1 minute and no manual editing of
  files; the agent's first turn runs with the profile's prompt.
- **SC-004**: Entering an agent's CLI from the console and coming back leaves the console in the
  same view, every time, on Linux, WSL, macOS and Windows.
- **SC-005**: With 3 projects and 10 agents, input stays responsive (a key press is reflected within
  200 ms) while the feeds update.
- **SC-006**: No text from agents or messages can change the terminal's state (colours, cursor,
  title, clipboard) outside the area where it is shown.

## Assumptions

- The human is the only user of the console; agents never use it (it refuses inside their sessions).
- Projects are known through the human tokens stored on this computer; there is no server-wide
  project listing in the console (the server's unauthenticated project list is a known weakness,
  not a source).
- Each project keeps its own server URL in its config; projects on different local servers are
  supported.
- Natural-language commands (forwarded to the lead) are out of scope for 006.
- Several live CLI panes side by side are out of scope; the planned herdr backend covers them.
- The interactive terminal toolkit is chosen in planning after a spike (candidate: Terminal.Gui v2),
  including suspend and resume around an interactive child process.
- The 005 security hotfix (`--as` inside agent sessions) and the review findings on agent identity
  are handled separately before or alongside 006; the console relies on `human` actions being
  possible only for the human.
