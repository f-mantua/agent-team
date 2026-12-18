# Feature Specification: Board v2 — navigation, open questions answered from the web, agent detail with live log

**Feature Branch**: `feat/007-board-v2`

**Created**: 2026-12-18

**Status**: Draft

**Input**: Board tasks T-23 (open questions panel with answers from the web) and T-25 (navigation
menu and focused views), human requests of 2026-12-16. Human decisions of 2026-12-18: answering
from the web uses a **separate answer token** (scoped to answering, with an expiry), the board
link stays read-only; the **live runner log** is part of this feature (the runner sends readable
log lines to the server, the agent view shows them live).

## Context

Today the web board (feature 002) is one page: kanban, team panel, live feed, task detail. It is
read-only except for task comments. The human answers agents' questions and runner permission
requests (`team permit`, feature 005, thread `perm-<agent>`) only with `team inbox` + `team answer`
in a terminal, and when no one answers in time a permission request expires and is denied. The
runner log of an agent exists only as local files on the machine running the runner (`team logs`).
Feature 006 adds a terminal console and a project switcher for the board (006 US5); this feature
builds on that switcher for multi-project.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Answer open questions from the web board (Priority: P1)

The human opens the board and sees, in a Questions view, every open question addressed to
`human` in the project: normal agent questions and runner permission requests. Each one shows who
asks, how long ago, when it expires (permission requests), the thread and the full request text.
The human answers yes/no to a permission request with one click, or writes a free-text answer to a
normal question. The answer is delivered exactly as if `team answer` had been used in a terminal.
Answered and expired questions disappear from the list live, also when they were answered from a
terminal or another browser.

**Why this priority**: unanswered permission requests block agents and expire as denials; the
human is often away from the terminal (phone, other PC). This is the main pain reported.

**Independent Test**: with one agent asking a question and a runner permission request open, open
the board with an answer-capable link, answer both from the page; the agent receives the answers
(the permission is allowed), both disappear from the list; a second open page sees them disappear
without reloading.

**Acceptance Scenarios**:

1. **Given** a permission request from `be-dev` open for 3 minutes with a 30-minute timeout,
   **When** the human opens the Questions view, **Then** it shows asker `be-dev`, age, time left
   before expiry, the tool and the command text, and Yes / No buttons.
2. **Given** that request, **When** the human clicks Yes, **Then** the runner allows the tool, the
   question disappears from every open board page within 2 seconds, and the feed shows the answer
   from `human`.
3. **Given** a normal `question` from `fe-dev`, **When** the human types an answer and sends it,
   **Then** `fe-dev` receives an `answer` from `human` in the question's thread.
4. **Given** the page was opened with the read-only link, **When** the human opens the Questions
   view, **Then** the questions are listed with the terminal command to answer each one, and no
   answer control is offered; the page says how to open an answer-capable link.
5. **Given** a question was answered in a terminal, **When** the board is open on the Questions
   view, **Then** it disappears from the list within 2 seconds.
6. **Given** the answer token has expired or was revoked, **When** the human tries to answer,
   **Then** the answer is refused, nothing is sent, and the page explains how to get a new link.

---

### User Story 2 - Navigation menu and focused views (Priority: P2)

The board gets a navigation menu with focused views: **Overview** (today's all-in-one page,
default), **Board** (kanban only), **Questions** (US1), **Agents** (list of agents; selecting one
opens the agent view, US3), **Feed** (full-height live feed with its filters). Each view has its own
address so it can be bookmarked and reloaded; the browser's back/forward buttons move between
views. The menu shows the number of open questions.

**Why this priority**: the single page is crowded; the human wants to look at only the questions,
only the log, only the kanban. It also hosts US1 and US3.

**Independent Test**: open the board, switch between all views from the menu, reload on each view
and land on the same view, use back/forward; the open-questions count in the menu changes live
when a question is asked or answered.

**Acceptance Scenarios**:

1. **Given** the board is open, **When** the human picks Feed in the menu, **Then** only the feed
   is shown, full height, with the same filters as today, and the address names the Feed view.
2. **Given** the address of a view (e.g. the Questions view of a project), **When** it is reloaded
   or opened from a bookmark in the same browser session, **Then** the same view opens; no token
   appears in the address.
3. **Given** two projects in the 006 switcher, **When** the human switches project on the
   Questions view, **Then** the Questions view of the other project is shown.
4. **Given** 2 open questions, **When** a third is asked, **Then** the menu count becomes 3 without
   reloading.

---

### User Story 3 - Agent view with live runner log (Priority: P2)

In the Agents view, selecting an agent opens its detail: role, CLI, status, current task, reserved
files, unacknowledged messages, its open questions, its recent messages, and — for agents started
by a runner — the runner state (waiting, working, attached, stopped, failed), the last turns
(start, duration, outcome, cost when known) and the **live log**: the same readable lines `team logs`
prints, updated as the runner writes them. The view also shows the terminal commands to follow
or take over the agent (`team logs -f <name>`, `team attach <name>`, `team restart <name>`), ready
to copy.

**Why this priority**: the human wants to see what an agent is doing and how it got to a question,
from the web; today this needs a terminal on the runner's machine.

**Independent Test**: start an agent with a runner (fake CLI), open its agent view, trigger a
turn: the log lines appear live in the page in the same text as `team logs`; the last-turns list
gets the new turn with its outcome; the commands shown can be copied and work in a terminal.

**Acceptance Scenarios**:

1. **Given** `fe-dev` runs under a runner and is in a turn, **When** the human opens its agent view,
   **Then** the recent log lines are shown and new lines appear within 2 seconds of being written.
2. **Given** an open permission request from `fe-dev`, **When** the human opens its agent view,
   **Then** the request is shown with the log lines that led to it, and (with an answer-capable
   link) it can be answered there as in US1.
3. **Given** an agent not started by a runner (manual session), **When** its view is opened,
   **Then** messages, status and questions are shown and the log area says that no runner log is
   available for this agent.
4. **Given** the runner's machine lost contact with the server, **When** contact comes back,
   **Then** log lines written meanwhile are sent (up to the retention limit) and the view shows a
   marker where lines are missing.
5. **Given** a log line containing control characters, markup or very long text, **When** it is
   shown, **Then** it is displayed as plain escaped text on one line (truncated with a marker),
   never interpreted.

---

### Edge Cases

- A question is answered in a terminal while the human is typing an answer on the web: the web
  answer is refused as "already answered" (nothing sent twice) and the question disappears.
- A permission request expires while the page is open: it disappears; an answer clicked after
  expiry is refused with "expired".
- Two browsers answer the same question at the same time: exactly one answer is delivered; the
  other gets "already answered".
- The answer token leaks (e.g. a shared screenshot of the address): the token is never in the
  address bar or in paths; it can be revoked from the CLI at any time; it expires on its own.
- An agent (any agent token) tries to use the answer operation or an answer token: refused; an
  answer token can never answer as anyone but `human`, and only questions addressed to `human` in
  its own project.
- A request from another site tries to post an answer with the human's browser: refused (origin
  and anti-forgery checks).
- A runner log line holds a secret printed by a tool: the board shows what the runner log holds;
  the log is visible only to holders of a board link of that project (same audience as the feed),
  and the docs say so. Lines that the runner already redacts stay redacted.
- Very chatty agents: the server keeps a bounded number of recent log lines per agent; older lines
  remain in the runner's local files only.
- An agent renamed or removed: its stored log lines are dropped with it.
- A project with no open questions: the Questions view says so; the menu count shows 0 or nothing.
- Read-only link holders: everything is visible, nothing can be answered.

## Requirements *(mandatory)*

### Functional Requirements

**Questions (US1)**

- **FR-001**: The board MUST list every open question addressed to `human` in the project: agent
  `question` messages without an answer from `human`, and runner permission requests not yet
  answered or expired; each with asker, age, thread, full text, and for permission requests the
  time left before expiry.
- **FR-002**: An answered or expired question MUST disappear from every open board page within 2
  seconds, whatever surface answered it.
- **FR-003**: With an answer-capable link the human MUST be able to answer a permission request
  with Yes or No, and a normal question with free text.
- **FR-004**: An answer from the web MUST go through the same server operation as `team answer`
  (same validation, same `answer` message from `human`, same thread), so the runner rules of
  feature 005 (FR-023: only a yes from `human` allows) apply unchanged.
- **FR-005**: A question MUST be answered at most once: a second answer (any surface) to an
  already answered or expired question MUST be refused with a clear reason and send nothing.

**Answer token (US1)**

- **FR-006**: The board link MUST stay read-only (plus task comments, as in 002). Answering MUST
  require a separate **answer token**, obtained by the human through the CLI (as an option of the
  command that opens the board), scoped to one project and to the answer operation only.
- **FR-007**: An answer token MUST expire (default 8 hours, settable by the human at creation,
  maximum 7 days) and MUST be revocable by the human from the CLI; revoking the board access MUST
  also revoke the answer tokens of that project.
- **FR-008**: An answer token MUST NOT appear in page addresses or paths; it MUST be kept only for
  the browser session. Answer requests MUST be refused when their origin is not the board's own
  server origin.
- **FR-009**: Agents MUST NOT be able to obtain, create or use an answer token, and an answer
  token MUST NOT allow any operation other than answering questions addressed to `human` in its
  project.
- **FR-010**: With a read-only link the Questions view MUST show, for each question, the terminal
  command that answers it, and explain how to open an answer-capable link.

**Navigation (US2)**

- **FR-011**: The board MUST offer a menu with the views Overview (default), Board, Questions,
  Agents and Feed, plus the agent view reached from Agents.
- **FR-012**: Each view MUST have its own address (per project, and per agent for the agent view)
  that survives reload and works with back/forward; addresses MUST NOT contain tokens.
- **FR-013**: The views MUST work with the 006 project switcher: switching project keeps the
  current view.
- **FR-014**: The menu MUST show the number of open questions, updated live.

**Agent view and live log (US3)**

- **FR-015**: The agent view MUST show role, CLI, status, current task, reserved files,
  unacknowledged messages, open questions from this agent, recent messages, and the terminal
  commands to follow, attach to and restart the agent.
- **FR-016**: For agents run by a runner, the runner MUST send its readable log lines (the same
  text `team logs` prints) and turn summaries (start, end, duration, outcome, cost when known) to
  the server; the agent view MUST show them live (new lines within 2 seconds).
- **FR-017**: The server MUST keep a bounded number of recent log lines per agent (default 2000)
  and the last 50 turn summaries; older data stays only in the runner's local files.
- **FR-018**: Sending log lines MUST NOT slow down or block the agent: when the server is
  unreachable the runner keeps working, buffers a bounded number of lines and sends them when
  contact returns; lines dropped meanwhile are marked as a gap.
- **FR-019**: Only the runner of an agent (with that agent's credentials) MUST be able to send log
  lines for it; reading them MUST require a board link (or human credentials) of that project.
- **FR-020**: Log lines, questions and every agent-written text MUST be shown as escaped plain
  text (same rules as the 006 console: control characters neutralised, one line, long text
  truncated with a marker).

**Compatibility**

- **FR-021**: Existing board links, CLI commands and agents keep working unchanged; the new runner
  log upload is ignored by older servers without failing the runner (version negotiation as in
  protocol 1.1).

### Key Entities

- **Open question**: a `question` to `human` (from an agent or from `team permit` in
  `perm-<agent>`), with asker, thread, text, created time, expiry (permission requests), state
  (open / answered / expired).
- **Answer token**: human-only credential for one project, scope "answer questions to human",
  created time, expiry, revoked flag; never shown in addresses.
- **Runner log line**: agent, time, turn number, readable text, kind (cli/runner event); bounded
  per agent.
- **Turn summary**: agent, turn number, start, end, duration, outcome, cost (optional).
- **View address**: project + view (+ agent), no secrets.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: The human can answer a permission request from a phone browser in under 15 seconds
  from opening the Questions view.
- **SC-002**: Answered or expired questions disappear from all open pages within 2 seconds in 95%
  of cases.
- **SC-003**: Zero answers delivered twice and zero answers accepted from anyone but `human` in the
  security tests (agent token, expired token, revoked token, foreign origin, other project).
- **SC-004**: New runner log lines appear in the agent view within 2 seconds in 95% of cases, and
  a server outage never stops or slows a running agent turn.
- **SC-005**: Every view can be reached from the menu in one click and reopened from its address
  after a reload.
- **SC-006**: Fewer permission requests expire unanswered: after a week of use, the share of
  expired permission requests is lower than before the feature (baseline from the runner logs).

## Assumptions

- The answer token is opened by the human with the existing board command (one extra option);
  default lifetime 8 hours fits a working day; maximum 7 days.
- The board and the server run on the human's machine or LAN (local-first); exposing the server
  to the internet is the human's choice and out of scope here, as in 002.
- Runner log lines sent to the server are the readable lines of `team logs` (feature 005 / T-17),
  not the raw CLI JSON; raw lines stay local.
- Bounded retention (2000 lines, 50 turns per agent) is enough for "how did we get here"; deeper
  history stays in `team logs` on the runner's machine.
- Multi-project uses the 006 switcher (006 US5); this feature does not change it.
- Answering from the 006 terminal console is already covered by 006; this feature adds the web.

## Out of Scope

- Sending directives, messages, creating or moving tasks, starting/stopping agents from the web
  (later write actions).
- Raw CLI JSON in the web log, log search, log download.
- Push notifications (browser/phone) for new questions.
- Accounts, users, or multi-human setups.
