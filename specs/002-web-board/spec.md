# Feature Specification: Web Board

**Feature Branch**: `002-web-board`

**Created**: 2026-11-28

**Status**: Draft

**Input**: User description: "Web board for Agent Team. A web page served by the same `team serve` process, opened already authenticated as human via a CLI command (`team board --web`), that shows in real time who is doing what: (1) kanban of tasks by status with assignee, time in status, blocked reason, dependencies; (2) team panel: each agent with role, CLI kind, status, current task, reserved files, number of unacknowledged messages (to spot agents that are 'asleep'); (3) live message feed with filters by agent, thread, type; (4) task detail with status history, related messages and comments. Task comments are a new concept: comments on a task are delivered as messages to the task assignee (and lead) so agents receive them in their inbox and can reply; available on all surfaces (REST, MCP, CLI, web). First version is read-only plus comments; write actions from the web are a later step. Plain HTML+JS embedded in the server, no frontend build. Everything in English. Strict TDD."

## Context

Feature 001 delivered the team protocol: agents in different CLIs exchange messages, claim tasks
on a board, publish contracts and reserve files, all through one local server. The human sees the
team through `team watch` (a raw event log), `team board` (a text list) and the API. During the
first real trial (the "Biblioteca" project: a tech lead, a tester and two devs on Copilot CLI and
Claude Code) the human could not answer the simplest questions at a glance: *who is working on
what right now? who is stuck? who has stopped listening?* This feature gives the human a live,
visual board of the project, and adds **task comments** so that feedback about a task reaches the
agents working on it.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - See the task board live (Priority: P1)

The human opens the project's board in a browser with one command and sees every task in a
column for its status (todo, doing, review, done, blocked). Each card shows its number, title,
assignee, how long it has been in its current status, the blocked reason when blocked and the
tasks it depends on. When an agent claims, moves or finishes a task, the card moves by itself,
without reloading the page.

**Why this priority**: It answers the main question ("what is happening?") and is useful on its
own, even without the other panels.

**Independent Test**: Start the server, create a project with a few tasks, open the board with
the CLI command; then claim and move a task from the CLI and verify that the card changes column
in the open page within a few seconds, with no reload.

**Acceptance Scenarios**:

1. **Given** a project with tasks in every status, **When** the human runs the open-board
   command in the project folder, **Then** the browser opens the board of that project, already
   authorized, showing each task in its status column with number, title and assignee.
2. **Given** the board is open, **When** an agent claims task T-3, **Then** T-3 moves from todo
   to doing and shows the agent as assignee, without reloading the page.
3. **Given** a task is blocked with a reason, **When** the human looks at its card, **Then** the
   reason is visible on the card.
4. **Given** task T-5 depends on T-2 and T-2 is not done, **When** the human looks at T-5,
   **Then** the card shows that it is waiting on T-2.
5. **Given** a task has been in doing for 40 minutes, **When** the human looks at its card,
   **Then** it shows the time in the current status (e.g. "40m").

---

### User Story 2 - See who is doing what, and who is asleep (Priority: P1)

Next to the board, a team panel lists every agent: name, team, role, which CLI it runs in, its
status (idle, busy, waiting, offline), the task it is working on, the files it has reserved and
how many messages it has received but not yet acknowledged. An agent that is offline, or that has
unread messages piling up while not waiting, is highlighted so the human can wake it up.

**Why this priority**: The trial showed that the costliest failure is an agent that silently stops
listening. Spotting it immediately saves the whole team's time.

**Independent Test**: With the board open, join two agents, have one start waiting and send
several messages to the other (which does not read them): the panel shows the first as waiting and
the second with a growing unread count and a warning highlight.

**Acceptance Scenarios**:

1. **Given** agents dev-1 (busy on T-3) and tester (waiting), **When** the human looks at the
   team panel, **Then** dev-1 shows "busy" and "T-3", tester shows "waiting".
2. **Given** dev-2 has 3 unacknowledged messages and no wait in progress, **When** the panel is
   shown, **Then** dev-2 shows 3 unread and is highlighted as needing attention.
3. **Given** dev-1 reserves `src/auth/**`, **When** the panel updates, **Then** dev-1 shows that
   reservation until it is released or expires.
4. **Given** an agent has had no activity for longer than the offline threshold, **When** the panel
   is shown, **Then** the agent appears as offline.

---

### User Story 3 - Comment on a task and have the agents receive it (Priority: P2)

The human (or any agent) writes a comment on a task, e.g. "please also cover the empty ISBN case".
The comment is stored on the task and delivered as a message to the people concerned: the task's
assignee, the lead of the task's team and everyone who commented before. Agents receive it in
their normal inbox (and wake up from their wait), and can reply with another comment on the same
task, from the CLI, from MCP or from the board.

**Why this priority**: It is the only new protocol capability of the feature and turns the board
from a monitor into a collaboration tool; it is also useful without the web page (CLI and MCP).

**Independent Test**: Comment on a task assigned to dev-1 from the CLI as human: dev-1's wait
returns with the comment; dev-1 replies with a comment from MCP; both comments appear, in order, in
the task's comment list on all surfaces.

**Acceptance Scenarios**:

1. **Given** T-3 assigned to dev-1 in team default with lead tech-lead, **When** the human comments
   on T-3, **Then** dev-1 and tech-lead each receive one message carrying the comment, the task
   number and its title.
2. **Given** dev-1 is waiting for messages, **When** a comment on its task arrives, **Then** the
   wait returns with that message.
3. **Given** dev-1 replies with a comment on T-3, **When** the human lists T-3's comments, **Then**
   both comments appear in chronological order with author and time, and the human (an earlier
   commenter) receives the reply.
4. **Given** a task with no assignee and no team lead, **When** an agent comments on it, **Then**
   the comment is stored and delivered to the human.
5. **Given** a comment, **When** anyone tries to change or delete it, **Then** it is not possible
   (comments are immutable, like messages).

---

### User Story 4 - Follow the conversation live (Priority: P2)

A feed shows the messages exchanged in the project as they happen: time, sender, recipients, type,
thread and text, with directives and bugs visually distinct. The human can filter the feed by
agent, by thread and by message type.

**Why this priority**: It replaces `team watch` for the human with something readable, but the
board and team panel already answer the most urgent questions.

**Independent Test**: With the board open, send messages of different types between agents and
verify they appear at the top of the feed in real time; apply a filter on one agent and verify only
its messages remain.

**Acceptance Scenarios**:

1. **Given** the board is open, **When** dev-1 sends a handoff to tester, **Then** the message
   appears in the feed within a few seconds with sender, recipient, type and text.
2. **Given** the feed shows messages of several agents, **When** the human filters by "tester",
   **Then** only messages sent by or to tester are shown, including new ones arriving later.
3. **Given** the page is opened after hours of work, **When** the feed loads, **Then** it shows the
   most recent messages first and older ones can be loaded on demand.

---

### User Story 5 - Open a task's full story (Priority: P3)

Clicking a card opens the task detail: description, assignee, dependencies, the full status
history (who moved it, when, with which reason), the messages that reference the task and its
comments, with a box to add a comment.

**Why this priority**: Valuable for understanding what happened on a task, but builds on the
previous stories.

**Independent Test**: Take a task through todo → doing → blocked → doing → review with comments
and a handoff referencing it; open its detail and verify that history, related messages and
comments are complete and ordered.

**Acceptance Scenarios**:

1. **Given** T-3 went through several statuses, **When** the human opens its detail, **Then** each
   transition is listed with author, time and reason.
2. **Given** a handoff message references T-3, **When** the human opens T-3, **Then** the handoff
   is listed among the related messages.
3. **Given** the detail is open, **When** the human writes a comment and sends it, **Then** it
   appears in the comment list and is delivered as in User Story 3.

---

### Edge Cases

- The server is restarted while the board is open: the page shows that it is disconnected,
  reconnects by itself when the server is back and catches up on everything it missed, with no
  duplicates.
- The board link is opened in another browser or after the access was revoked: the page shows a
  clear "not authorized" message explaining how to get a new link with the CLI command.
- The open-board command is run outside a project folder or with the server down: it fails with the
  same clear errors as the other commands (no project found / server unreachable).
- A project with many tasks (hundreds) and a long history (thousands of messages): the board stays
  responsive; done tasks can be collapsed; the feed loads history in pages.
- A comment on a task number that does not exist: rejected with a "task not found" error.
- An empty comment, or one longer than the message size limit: rejected with a validation error.
- A commenter who is also the assignee or lead does not receive their own comment.
- Two projects on the same server: a board link only ever shows its own project.
- Message text containing markup or scripts is shown as plain text, never executed.

## Requirements *(mandatory)*

### Functional Requirements

**Opening the board**

- **FR-001**: The server MUST serve the board as a web page of the project, from the same process
  and address as the existing API, with no separate installation or build step.
- **FR-002**: The CLI MUST provide a command that opens the current project's board in the default
  browser, already authorized as the human, and prints the link so it can be opened manually.
- **FR-003**: Access to the board MUST require the human's authorization for that project; a link
  MUST NOT give access to any other project, and access MUST be revocable by the human.
- **FR-004**: The board MUST be read-only in this version except for adding comments: it MUST NOT
  offer creating, assigning or moving tasks or sending directives.

**Task board**

- **FR-005**: The board MUST show every task in one of five columns (todo, doing, review, done,
  blocked) with number, title and assignee.
- **FR-006**: Each card MUST show the time spent in the current status, the blocked reason when
  blocked, and the tasks it depends on that are not yet done.
- **FR-007**: The board MUST update within 3 seconds of any task change, without a page reload.
- **FR-008**: The human MUST be able to filter the board by team and by assignee, and to collapse
  the done column.

**Team panel**

- **FR-009**: The team panel MUST list every agent of the project with name, team, role, CLI kind,
  status (idle, busy, waiting, offline), current task(s) in doing, active file reservations and the
  number of unacknowledged messages.
- **FR-010**: The panel MUST highlight agents that need attention: offline agents, and agents with
  unacknowledged messages that are not waiting.
- **FR-011**: The panel MUST update within 3 seconds of any change to the data it shows.

**Message feed**

- **FR-012**: The feed MUST show project messages newest first with time, sender, recipients,
  type, thread, priority and text, and MUST add new messages within 3 seconds.
- **FR-013**: The feed MUST be filterable by agent (as sender or recipient), thread and type, and
  filters MUST also apply to messages arriving later.
- **FR-014**: The feed MUST load older messages on demand, in pages.
- **FR-015**: All text written by agents or the human MUST be displayed as plain text, never
  interpreted as markup or code.

**Task comments (protocol, all surfaces)**

- **FR-016**: Any member of the project (agents and the human) MUST be able to add a comment to an
  existing task, identified by its number (T-n) or id.
- **FR-017**: A comment MUST be immutable and record author, time and text; it MUST follow the same
  size limits as a message body.
- **FR-018**: A new comment MUST be delivered as a message to: the task's assignee, the lead of the
  task's team, and the authors of earlier comments on the task, excluding the comment's author and
  without duplicates; if nobody remains, it MUST be delivered to the human (unless the human is the
  author).
- **FR-019**: The delivered message MUST identify the task (number and title), carry the comment
  text, and belong to a conversation thread dedicated to that task, so replies stay together.
- **FR-020**: Comments MUST be listable per task in chronological order on every surface.
- **FR-021**: Adding and listing comments MUST be available with equivalent behaviour from the
  REST API, the MCP tools, the CLI and the board, and MUST be covered by the protocol document and
  the agent instructions (TEAM.md).
- **FR-022**: Adding a comment MUST be recorded in the project's event history so that live views
  show it.

**Task detail**

- **FR-023**: The task detail MUST show description, assignee, dependencies, the full status
  history (status, author, time, reason), the messages that reference the task and its comments.
- **FR-024**: The task detail MUST allow the human to add a comment (FR-016–FR-019).

**Live updates and resilience**

- **FR-025**: When the connection to the server is lost, the board MUST show it, retry
  automatically and, once reconnected, show everything that happened meanwhile, without duplicates.
- **FR-026**: The board MUST stay usable with at least 500 tasks, 20 agents and 10,000 messages in
  a project.

**Agent-facing consistency**

- **FR-027**: The board MUST NOT change how messages are delivered or acknowledged: viewing the
  board MUST NOT mark any agent's messages as delivered or acknowledged.

### Key Entities

- **Task comment**: a remark about a task. Belongs to exactly one task of one project; has author
  (an agent or the human), time and text; immutable; ordered by time. Each comment produces one
  message delivered to the people concerned with the task.
- **Board access**: the human's authorization to view a project's board in a browser; tied to one
  project; obtained through the CLI; revocable.
- **Board view** (derived, not stored): the combination of tasks, agents with their live status,
  current tasks, reservations and unacknowledged counts, and recent messages, as shown on the page.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: From a project folder, the human gets the live board open in the browser with a
  single command in under 5 seconds.
- **SC-002**: Any task, agent or message change is visible on an open board within 3 seconds, in
  100% of the test runs.
- **SC-003**: Looking only at the board, the human can answer "who is working on what, who is
  blocked and who is not listening" for a team of 4 agents in under 30 seconds.
- **SC-004**: In a re-run of the trial scenario, an agent that stops listening is noticed from the
  board (highlighted) instead of by asking agents directly.
- **SC-005**: A comment written on a task reaches every concerned agent's inbox within 3 seconds
  and wakes agents that are waiting, from any of the four surfaces.
- **SC-006**: After a server restart, an open board recovers by itself within 10 seconds of the
  server being back, with no missing or duplicated items.
- **SC-007**: With 500 tasks, 20 agents and 10,000 messages, the board opens in under 3 seconds and
  stays responsive.
- **SC-008**: No text entered by agents or the human is ever executed or rendered as markup on the
  board (verified with hostile content in tests).

## Assumptions

- The board is for the human on the same machine as the server (local-first, as in v1); access from
  other machines and multi-user accounts come with the multi-machine version (v3).
- Only one browser user role exists in this version: the human. Agents keep using CLI and MCP.
- Write actions from the web (create/assign/move tasks, send directives, manage reservations) are
  out of scope and planned as a follow-up feature.
- Comment recipients are assignee, team lead and earlier commenters (with the human as fallback);
  the human can always follow comments on the board and in the feed, so they are not notified of
  every comment.
- "Related messages" of a task are the messages that reference it explicitly (task reference) or
  belong to the task's comment thread.
- The board uses the existing event history and live event stream; no separate notification
  channel is introduced.
- Modern evergreen desktop browsers are supported; mobile layout is best-effort.
- Adding comments is a backward-compatible protocol addition (minor protocol version bump).
- The page is delivered with the server (no frontend toolchain), consistent with the project's
  single-process, local-first principles; everything is written in English.
