# Feature Specification: Team Messaging v1 — protocol and tooling for collaboration between agents

**Feature Branch**: `001-team-messaging`

**Created**: 2026-11-28

**Status**: Draft

**Input**: User description: "A communication protocol between agents and a multi-agent framework
across different CLIs (GitHub Copilot CLI, Claude Code, etc.). Separate sessions exchange messages
like a real team: (1) a tech lead coordinates secondary agents in other CLIs and the human can step
in on anyone; (2) dev and tester pass work and bugs to each other; (3) several devs in a chain
(library → API → frontend) communicate signatures to each other; (4) multiple teams communicating
with each other. Today the experiment uses a shared file with background tasks and polling in
Copilot: it needs to be standardized. The system offers a CLI/API and a tool server for agents
(MCP), lightweight local storage in a file, with possible future integrations (e.g. a GitHub
board). A single server per machine serves multiple projects, each with its own board as an
initialization parameter, in a single database per instance, with complete isolation between
projects."

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Dev ↔ tester work handoff (Priority: P1)

Two agent sessions, in two separate terminals, join the same team with the roles `dev` and
`tester`. The dev finishes a piece of work and sends the tester a handoff message with the
references (branch, files). The tester, which was waiting, is woken up by the arrival of the
message, tests, and replies with a bug message in the same thread. The dev, in turn waiting,
receives the bug, fixes it and hands it over again. The cycle continues until the tester confirms.

**Why this priority**: It is the minimal cycle that replaces the current experiment (shared file +
polling) and demonstrates the value of the protocol: identity, sending, receiving, waiting,
acknowledgement.

**Independent Test**: Start two sessions, register them, run three rounds of handoff → bug → handoff
→ confirmation using only the terminal commands, and verify that each message arrives once, in
order, in the same thread, with no human intervention.

**Acceptance Scenarios**:

1. **Given** an empty team, **When** an agent registers as `dev-1` with role `dev`,
   **Then** it appears in the team's member list with role, CLI type and status.
2. **Given** `tester` waiting for messages, **When** `dev-1` sends it a handoff,
   **Then** the tester's wait ends within 2 seconds, returning the complete message
   (sender, type, thread, text, references).
3. **Given** a received message, **When** the recipient acknowledges it (ack), **Then** the
   message no longer appears among the unread ones and the sender can see that it was acknowledged.
4. **Given** an unacknowledged message, **When** the recipient reads its inbox again,
   **Then** the message is still there (no message is lost).
5. **Given** a `login` thread with several messages, **When** an agent asks for the thread's history,
   **Then** it receives all the messages in chronological order.

---

### User Story 2 - The human steps in on any agent (Priority: P1)

The human user, from their own terminal, sees all of the team's traffic in real time, writes to a
single agent or to the whole team, sends priority directives and asks questions while waiting for
the answer. At any moment they can also step directly into an agent's session (waiting or
working) and talk to it, without breaking the team's collaboration.

**Why this priority**: Human control is a principle of the constitution; without it the team of
agents cannot be governed.

**Independent Test**: With two active agents, the human sends a directive to `dev-1` and a question
to `tester`; verify that the directive is presented as a priority, that the answer to the question
reaches the human, and that the real-time view shows all the messages exchanged.

**Acceptance Scenarios**:

1. **Given** an active team, **When** the human opens the traffic view, **Then** they see every new
   team message within 2 seconds of it being sent.
2. **Given** `dev-1` has unread normal messages, **When** the human sends it a `directive`,
   **Then** on the next inbox read the directive is presented first.
3. **Given** the human sends a question to `tester` asking to wait for the answer, **When** the
   tester answers in the thread, **Then** the human receives the answer without having to check manually.
4. **Given** an agent is waiting for messages in the background, **When** the human writes directly
   in that agent's session, **Then** the agent answers the human and waiting for team messages
   is not lost (it can be resumed without losing messages).

---

### User Story 3 - Agents use their own CLI's native tools (Priority: P1)

Every agent can perform all protocol operations both through terminal commands and through native
tools exposed by the server according to the agent tool standard (MCP), without having to know the
command syntax. The two routes produce exactly the same result.

**Why this priority**: It is what makes the system independent of the CLI (Copilot, Claude Code,
others) and reduces agents' formatting errors.

**Independent Test**: Connect a Copilot session and a Claude Code session to the server as tools;
have one send a message to the other through the tools and verify that the same message is also
visible and identical via terminal command.

**Acceptance Scenarios**:

1. **Given** an agent connected to the server's tools, **When** it lists the available tools,
   **Then** it finds at least registration, sending, inbox reading, ack, waiting, tasks and
   contracts, each with a description of its parameters.
2. **Given** a message sent via tool, **When** the recipient reads via terminal command,
   **Then** it sees the same message with the same fields.
3. **Given** an invalid parameter (e.g. a nonexistent message type), **When** the agent invokes
   the tool, **Then** it receives an explicit error explaining what to fix and nothing is stored.

---

### User Story 4 - The tech lead coordinates the team with a task board (Priority: P2)

An agent with role `lead` breaks the work down into tasks on the shared board and assigns them to
members (or leaves them free to be taken). Agents take a task, update its status and report
blockers; the lead and the human see the overall progress.

**Why this priority**: It enables the "tech lead + secondary agents" scenario and gives structure to
the work beyond simple messages.

**Independent Test**: The lead creates three tasks, assigns one to `dev-1`, two agents try to take
the same free task at the same time; verify that only one gets it and that the board shows correct
statuses and assignees.

**Acceptance Scenarios**:

1. **Given** the lead creates a task assigned to `dev-1`, **When** the task is created, **Then**
   `dev-1` automatically receives a `task` message referencing it.
2. **Given** a free task, **When** two agents take it at the same time, **Then**
   exactly one becomes its assignee and the other receives an explicit refusal.
3. **Given** a task in progress, **When** the assignee moves it to `blocked` with a reason,
   **Then** the lead receives a notification with the reason.
4. **Given** the board, **When** the human or the lead look at it, **Then** they see all tasks with
   status (`todo`, `doing`, `review`, `done`, `blocked`), assignee and last update.

---

### User Story 5 - Shared contracts between chained devs (Priority: P2)

The library dev publishes the contract (signatures, interfaces) of their component. The API dev
and the frontend dev subscribe to that contract: they always read the current version and are
notified when it changes, with an indication of what changed.

**Why this priority**: It enables the "library → API → frontend" scenario without agents having
to keep asking each other for signatures.

**Independent Test**: Publish the `auth-lib` contract v1, subscribe two agents, publish v2;
verify that both receive a notification referencing the new version and that v1 remains
readable.

**Acceptance Scenarios**:

1. **Given** an agent publishes the `auth-lib` contract, **When** another agent requests it,
   **Then** it gets the content of the latest version, the author and the date.
2. **Given** two agents subscribed to `auth-lib`, **When** the author publishes a new version,
   **Then** both receive a `contract` message with the old and new versions.
3. **Given** several versions of a contract, **When** an agent asks for a previous version,
   **Then** it gets it unchanged.

---

### User Story 6 - File reservations to avoid conflicts (Priority: P3)

An agent declares that it is modifying a set of files (advisory reservation). Other agents that
try to reserve overlapping files are told who is already using them.

**Why this priority**: It reduces conflicts when several agents work on the same repository, but
working on separate branches already mitigates the problem.

**Independent Test**: `dev-1` reserves `src/auth/**`; `dev-2` tries to reserve `src/auth/login.ts`
and receives a warning with the name `dev-1`; after the release, `dev-2`'s reservation succeeds.

**Acceptance Scenarios**:

1. **Given** an active reservation by `dev-1`, **When** `dev-2` reserves overlapping files,
   **Then** it receives a conflict stating the owner and expiry of the reservation.
2. **Given** an expired or released reservation, **When** another agent reserves the same
   files, **Then** the reservation succeeds.

---

### User Story 7 - Multiple teams communicating (Priority: P3)

On the same machine there are multiple teams (e.g. `backend` and `frontend`). Every agent is
addressable as `name@team`; you can write to an entire team (broadcast) or to its lead. Messages
between different teams are possible only with the explicit address of the recipient team.

**Why this priority**: It enables the "team of teams" scenario; advanced routing (hierarchies,
automatic gateways) is deferred to later versions.

**Independent Test**: Create two teams with a lead each; the `backend` lead writes to
`lead@frontend` and to `@frontend`; verify that the first message reaches only the lead and the
second all members of `frontend`, and none reaches members of other teams.

**Acceptance Scenarios**:

1. **Given** two teams, **When** the `backend` lead writes to `@frontend`, **Then** every member
   of `frontend` receives the message, and no member of other teams receives it.
3. **Given** an agent with role `dev` in the `backend` team, **When** it tries to write to `@all` or
   to `@frontend`, **Then** the send is rejected with an error telling it to write to the lead or
   to the human; **When** it writes to `@backend`, **Then** all the other members of `backend` receive it.
4. **Given** the human writes to `@all`, **When** the message is sent, **Then** all agents of all
   teams in the project receive it, and no agent of other projects does.
2. **Given** an agent addresses only `tester` without a team, **When** the sender belongs to
   `backend`, **Then** the message is addressed to `tester@backend`.

---

### User Story 8 - Multiple projects on the same server, board as a parameter (Priority: P2)

On the same machine the human works on several projects (e.g. `shop-backend` with 2 agents and
`app-mobile` with 3 agents), all served by the same server instance. When each project is
initialized, you specify where its task board is (local, or in the future a GitHub board);
that project's agents find the tasks there without needing to know. Projects are completely
isolated: messages, tasks, contracts and members of one project are never visible from another.

**Why this priority**: It is the real everyday usage (several repositories in parallel) and the
basis for connecting each project to its own external board in the future.

**Independent Test**: Initialize two projects with the same team name and agents with the same
names (`dev-1` in both); exchange messages in each and verify that no message, task or contract
crosses projects and that each project reports its own board configuration.

**Acceptance Scenarios**:

1. **Given** a project folder without configuration, **When** the human runs the
   initialization specifying name and board, **Then** the project receives a generated unique
   identifier, is registered on the server and the configuration is saved in the folder.
2. **Given** a project already registered with the name `shop`, **When** another project is
   initialized with the same name, **Then** the operation reports the conflict and proposes an
   alternative name; the two projects remain distinct by their identifier.
3. **Given** two active projects with agents of the same name, **When** `dev-1` of the first sends
   to `tester`, **Then** the message reaches only `tester` of the first project.
4. **Given** an agent started inside a project folder (or one of its subfolders),
   **When** it uses commands or tools without specifying the project, **Then** it automatically
   operates on that folder's project.
5. **Given** a project configured with the `local` board, **When** an agent asks for its tasks,
   **Then** it gets them from the project's board; changing the board provider in the configuration,
   the tools and commands used by the agent stay the same.

---

### Edge Cases

- **Nonexistent recipient**: sending to an unregistered agent or team fails with an explicit
  error; no message is stored.
- **Offline recipient**: the message is queued anyway and delivered on its next read or wait;
  the sender sees the status "not yet read".
- **Duplicate send** (the same message re-sent after a network error): with the same idempotency
  key the message is stored only once.
- **Wait with no messages**: the wait ends when the given timeout expires, with a
  "no messages" outcome distinguishable from an error.
- **Server not running**: commands and tools return a clear error saying how to start it,
  without hanging indefinitely.
- **Server restart**: no message, task or contract is lost; ongoing waits end with a recoverable
  error and can be restarted.
- **Name already in use**: registering with a name already active in the team fails, unless it
  is the same session registering again (resume after a crash), which recovers its own inbox.
- **Message too large**: texts over 64 KB are rejected, suggesting the use of file references.
- **Inactive agent**: an agent that shows no sign of life beyond the configured threshold is
  shown as `offline` without being removed or losing its messages.

## Requirements *(mandatory)*

### Functional Requirements

**Identity and teams**

- **FR-001**: The system MUST allow a session to register in a team with a name, a role
  (`lead`, `dev`, `tester`, `reviewer`, `human` or custom) and a CLI type.
- **FR-002**: The system MUST keep a status for every agent (`idle`, `busy`, `waiting`,
  `offline`) and the time of its last activity.
- **FR-003**: The system MUST allow listing teams and members with role and status.
- **FR-004**: The human MUST be represented as the special member `human` present in every team.

**Messages**

- **FR-005**: Every message MUST contain: a unique sortable identifier, the protocol version,
  sender, one or more recipients, type, thread, the message it replies to if any, priority,
  text, references (files, commits, URLs, tasks, contracts), send time.
- **FR-006**: Message types MUST include at least: `task`, `status`, `handoff`, `bug`,
  `question`, `answer`, `contract`, `directive`, `ack`, `info`.
- **FR-007**: Recipients MUST be able to be an agent (`name` or `name@team`), an entire team
  (`@team`), a team's lead (`lead@team`), the human (`human`) or all agents in the project
  (`@all`, excluding the sender; never agents of other projects).
- **FR-007a**: `@all` and broadcasting to a team other than one's own MUST be usable only by the
  human and by agents with role `lead`. All agents can write to their own team
  (`@<my-team>`). In other cases the send MUST fail with an explicit error; to communicate
  outside its own team an agent writes to its lead, to the human or to individual agents.
  `all`, `human` and `lead` are reserved names and cannot be used for teams or agents.
- **FR-008**: Messages MUST be immutable after sending; read/acknowledgement state is tracked
  separately for each recipient.
- **FR-009**: The system MUST guarantee that every message is delivered at least once to every
  recipient and stays visible as unread until it is acknowledged.
- **FR-010**: Sending MUST accept an optional idempotency key that prevents duplicates.
- **FR-011**: Reading the inbox MUST return `directive` messages first, then the other messages by
  priority and order of arrival.
- **FR-012**: The system MUST allow viewing the complete history of a thread.
- **FR-013**: An agent MUST be able to send a `question` and wait for the corresponding `answer`
  with a timeout.

**Waiting and wake-up**

- **FR-014**: An agent MUST be able to wait for new messages with an operation that ends as soon
  as at least one unread message arrives, or when a configurable timeout expires.
- **FR-015**: Waiting MUST be runnable as a background process from any CLI able to run terminal
  commands, without requiring CLI-specific integrations.
- **FR-016**: Interrupting a wait MUST NOT cause messages to be lost or implicitly acknowledged.

**Task board**

- **FR-017**: The system MUST allow creating tasks with a title, a description, an optional
  assignee, optional dependencies on other tasks and references.
- **FR-018**: Task statuses MUST be `todo`, `doing`, `review`, `done`, `blocked`, with a
  history of status changes (who, when, reason).
- **FR-019**: Claiming a free task MUST be atomic: with concurrent requests only one agent
  gets it.
- **FR-020**: Assignments and transitions to `blocked` or `review` MUST automatically generate
  messages to the assignee or the team's lead.

**Contracts**

- **FR-021**: An agent MUST be able to publish a contract with a name, textual content and a
  description; every publication creates a new numbered version, previous ones remain readable.
- **FR-022**: Agents MUST be able to subscribe to a contract and receive a `contract` message
  on every new version.

**File reservations**

- **FR-023**: An agent MUST be able to reserve, in an advisory way, a set of paths/patterns with
  an expiry, release them, and receive an explicit conflict on overlaps with other agents' active
  reservations.

**Access surfaces**

- **FR-024**: All operations MUST be available through terminal commands, through a local HTTP
  programming interface and through native agent tools (MCP), with the same behavior and the
  same errors.
- **FR-025**: Terminal commands MUST offer human-readable output and structured output (JSON)
  for agents and scripts.
- **FR-026**: The human MUST have a real-time view of all traffic, filterable by team, agent,
  thread and type.

**Instructions for agents**

- **FR-027**: The project MUST provide a standard instructions file that an agent reads to join a
  team: who it is, who the members are, how to communicate, when to wait, priority of directives,
  behavior when the human talks to it directly.
- **FR-028**: The system MUST provide a command that generates the configuration needed to
  connect a supported CLI (at least Copilot CLI and Claude Code) to the server's tools.

**Durability, observability, extensibility**

- **FR-029**: All data of all projects (projects, teams, agents, messages, read states,
  tasks, contracts, reservations, events) MUST persist in a single store per server instance,
  created automatically on first start and upgraded automatically between versions, and MUST
  survive a server restart.
- **FR-030**: Every relevant event MUST be recorded in a log viewable in chronological order.
- **FR-031**: Tasks and messages MUST be able to be synchronized in the future with external
  systems (e.g. a GitHub board) through an extension point, without changing the protocol; no
  external integration is included in this version.

**Projects and boards**

- **FR-032**: The system MUST allow initializing a project in a folder by specifying a readable
  name and the task board; initialization generates a unique and immutable project identifier and
  saves the configuration (identifier, name, server address, board) in a file in the folder,
  shareable under version control and free of secrets.
- **FR-033**: A project's readable name MUST be unique per server instance; a name conflict MUST
  be reported with an alternative suggestion. The project's identity is always the identifier,
  never the name.
- **FR-034**: Every piece of data (team, agent, message, task, contract, reservation, event) MUST
  belong to exactly one project and MUST NOT be readable or modifiable in the context of another
  project; team and agent names are unique only within the project.
- **FR-035**: Terminal commands and agent tools MUST determine the project in use automatically
  from the working folder (walking up the folders to the configuration) or from an explicit
  parameter; with no determinable project they MUST fail with an explicit error.
- **FR-036**: Initialization MUST generate, for the project, the configuration to connect the
  supported CLIs to the server's tools already bound to that project, and the instructions file
  for agents with information about the project and its board.
- **FR-037**: The task board MUST be a project parameter with a provider (`local` in this
  version; `github` planned) and its settings; agents' and the human's task operations MUST be
  identical regardless of the provider.
- **FR-038**: Every task MUST be able to carry an external identifier and link (e.g. an issue on
  a GitHub board) to connect it with the provider's board.
- **FR-039**: Registering an agent MUST return a session token bound to project, team and agent,
  to be used in subsequent operations; an operation with a token from another project MUST be
  rejected.
- **FR-040**: References in messages MUST be able to point to shareable git objects (branch,
  commit, pull request, indicating whether already published on the remote) in addition to local
  paths.

### Key Entities

- **Project**: isolated container of everything else; generated unique identifier, readable name
  unique on the server, source folder, board configuration (provider and settings).
- **Team**: a group of agents with a name unique in the project; has an optional lead.
- **Agent**: a team member; name, role, CLI type, status, last activity, session token.
  Address `name@team`, unique in the project.
- **Message**: the protocol's immutable envelope (see FR-005); belongs to a thread.
- **Thread**: a conversation identified by a name/ID that groups related messages.
- **Receipt**: a message's delivery state for a single recipient (delivered, read,
  acknowledged, with timestamps).
- **Task**: a unit of work on the project board; status, assignee, dependencies, history,
  optional external identifier/link.
- **Contract**: an interface published by an agent, with versions and subscribers.
- **FileReservation**: an advisory reservation of paths with owner and expiry.
- **Event**: an audit log entry (type, actor, time, reference to the object).

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: A waiting agent receives a new message within 2 seconds of sending in 95% of
  cases on a single machine.
- **SC-002**: The dev ↔ tester scenario completes 5 consecutive rounds of handoff → bug → handoff
  with no human intervention and zero lost or duplicated messages.
- **SC-003**: After a server restart during an active scenario, 100% of messages, tasks and
  contracts are still present and the scenario resumes without losses.
- **SC-004**: A new agent session joins an existing team and sends its first message
  in less than 2 minutes by following only the instructions file.
- **SC-005**: At least two different agent CLIs (Copilot CLI and Claude Code) collaborate in the
  same team, completing the dev ↔ tester scenario.
- **SC-006**: For every operation, the result obtained from the command, the HTTP interface and
  the agent tool is identical (verified by automated tests on 100% of operations).
- **SC-007**: The system handles 20 concurrent agents on one machine with the same
  performance as SC-001.
- **SC-008**: The human sees any team message in the real-time view within 2 seconds.
- **SC-009**: With two active projects on the same server, with teams and agents of the same
  names, zero messages, tasks or contracts are visible in the wrong project (verified by
  automated tests).
- **SC-010**: Initializing a new project and having it ready for the first agent takes a single
  command and less than 1 minute.

## Assumptions

- All sessions run on the same machine (including WSL); multi-machine communication is out of
  scope for v1. The server address is configurable per project anyway, so that the instance can
  later be moved to a shared or cloud server without changing the protocol.
- Roadmap: **v1** (this spec) local only, `local` board; **v2** GitHub board as a provider;
  **v3** agents on different machines communicating with each other (shared or federated server).
  v1 MUST NOT preclude v2 and v3: configurable server address, session token in the protocol,
  storage behind interfaces, shareable git references, replaceable board provider.
- Coordination between different people in v1/v2: each person has their own agents and their own
  local server; who works on which task is coordinated on the shared board and the git
  repository. Messaging between agents on different machines is planned for v3.
- No user authentication in v1: the server accepts local connections only; the session token
  (FR-039) identifies agent and project, it does not protect against malicious users.
- One server instance = a single data store containing all projects; multiple instances on the
  same machine are possible on different ports and data folders.
- Agent sessions remain interactive in normal terminals: the human can always step into them
  directly; the system does not manage starting or closing the agents' CLIs.
- Wake-up is based on background waiting (a command that exits when a message arrives);
  CLI-specific hooks are future optimizations.
- The agent tool standard adopted is MCP, supported by Copilot CLI and Claude Code.
- Contracts and messages contain text; binary files and large artifacts are shared through
  references to paths in the repository.
- Retention: data is kept indefinitely in the local file; cleanup/archiving is out of scope.
- Integrations with GitHub (Projects, Issues) and other systems are out of scope, but provided for
  by the extension point (FR-031).
- The format of the user's existing file-based experiment can be imported or ignored;
  no backward compatibility is required.
