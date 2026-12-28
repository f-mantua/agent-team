# Feature Specification: Permission delegation and autopilot

**Feature Branch**: `feat/t43-permission-delegation`

**Created**: 2026-12-27

**Status**: Draft, waiting for the human's approval (no code before it)

**Input**: T-43, "Improve permission handling: let agents run on autopilot, or be managed by the coordinator and not only by the human", with the human's decisions of 2026-12-27.

## Summary

Today every action outside an agent's allow rules stops the agent until the human answers. With this
feature each permission request takes one of three routes:

| Route | What goes there | Who decides |
|---|---|---|
| **Autopilot** | Actions recognized as inside the agent's own scope | The runner, by rule, at once |
| **Lead** | Everything else that is not in an escalation category | The lead of the agent's team; a yes takes effect after an undo window |
| **Human** | Escalation categories, the lead's own requests, and requests the lead did not answer | The human only |

When a request matches several routes, it takes the strictest one. When it cannot be read with certainty, it goes to the human. Details: [contracts/delegation.md](contracts/delegation.md).

## User Scenarios & Testing *(mandatory)*

### User Story 1 - The lead answers for the human (Priority: P1)

An agent needs an action outside its rules. Its lead gets the request, answers yes or no with a
reason, and the agent goes on. The human is not interrupted.

**Why this priority**: it removes the main cause of blocked agents, and is useful without autopilot.

**Independent Test**: with delegation on and autopilot off, an agent asks for an action outside every
escalation category. The lead's answer decides it and the human gets no question.

**Acceptance Scenarios**:

1. **Given** delegation is on, **When** an agent asks for a non-escalated action, **Then** the lead of its team receives the whole request and the human receives no question.
2. **Given** a request with the lead, **When** the lead says no with a reason, **Then** the action is denied at once and the agent sees the reason.
3. **Given** a request with the lead, **When** the lead says yes without a reason, **Then** the answer is not accepted, the lead is told why, and the request stays open.
4. **Given** a request with the lead, **When** another agent answers, including the one asking, **Then** the answer is ignored and recorded.
5. **Given** the lead does not answer within the lead time limit, **When** the limit passes, **Then** the request goes to the human, marked as not answered by the lead.
6. **Given** the lead itself needs a permission, **When** it asks, **Then** the request goes to the human.

---

### User Story 2 - Some actions always reach the human (Priority: P1)

The human knows that a push, a deletion outside the worktree or a use of credentials can never be
approved by an agent.

**Why this priority**: delegation is not safe without it, so it ships together with story 1.

**Independent Test**: request one action for each default category. All reach the human, and a yes
from the lead changes nothing.

**Acceptance Scenarios**:

1. **Given** the default settings, **When** an agent asks to push, **Then** only the human can approve, and the request names the category.
2. **Given** an escalated request, **When** the lead answers yes, **Then** the answer is ignored and recorded, and the request stays open for the human.
3. **Given** a command that joins a harmless action with a push, **When** it is requested, **Then** the whole command goes to the human.
4. **Given** a request in the lead's hands, **When** the lead passes it up, **Then** it goes to the human with the lead's note.

---

### User Story 3 - The human can see and undo (Priority: P1)

The human sees in the feed and on the board what the lead answered and why. A lead approval waits
for a short undo window, and the human can block it during that time.

**Why this priority**: it is the human's control over what the lead approves.

**Independent Test**: the lead approves a request and the human blocks it within the window. The
action never runs, and both events are visible.

**Acceptance Scenarios**:

1. **Given** the lead said yes, **When** the undo window is open, **Then** the action has not started, and the console and the board show the action, the reason, the time left and a way to block it.
2. **Given** an open undo window, **When** the human blocks the approval, **Then** the action is denied and the agent is told that the human blocked it.
3. **Given** an open undo window, **When** it ends without a block, **Then** the action is allowed once.
4. **Given** the window has ended, **When** the human tries to block, **Then** they are told it is too late and that the action was already allowed.
5. **Given** any request still open, **When** the human answers it first, **Then** the human's answer is final, with no undo window.

---

### User Story 4 - Autopilot inside the agent's own scope (Priority: P2)

An agent edits files in its worktree, builds, tests and commits on its own branch without asking
anyone.

**Why this priority**: it removes most requests, but needs the routes and the log of stories 1–3.

**Independent Test**: with autopilot on, an agent edits, builds, tests and commits in its worktree
with no question sent. One step outside (a file in another folder) goes to the lead.

**Acceptance Scenarios**:

1. **Given** autopilot is on, **When** the agent edits a file in its worktree, runs a listed build or test command, or commits on its own branch, **Then** the action is allowed at once and recorded as autopilot, with the rule that matched.
2. **Given** autopilot is on, **When** an action touches a path outside the worktree, even through a link or `..`, **Then** autopilot does not approve it.
3. **Given** autopilot is on, **When** a command is clear but not listed, **Then** the request goes to the lead; **When** the command cannot be read with certainty, **Then** it goes to the human.
4. **Given** autopilot is on, **When** the agent edits a file that sets permissions, hooks or team rules inside its worktree, **Then** the request goes to the human.
5. **Given** two agents share one working folder, **When** autopilot is requested for either, **Then** the start is refused with the reason, since neither has a scope of its own.

---

### User Story 5 - Choose the settings per project and per agent (Priority: P3)

The human turns delegation and autopilot on, and changes the categories and the time limits, for the
project or for one agent.

**Why this priority**: the defaults already cover the common case.

**Independent Test**: add a category for the project and one more for a single agent, then check the
route of the same request from two agents.

**Acceptance Scenarios**:

1. **Given** a project without these settings, **When** the team starts, **Then** permissions work exactly as before.
2. **Given** a category added for one agent, **When** that agent and another make the same request, **Then** only the first one's goes to the human for that category.
3. **Given** a change that gives agents more freedom, **When** the team starts or restarts, **Then** nothing changes until the human confirms that exact change.
4. **Given** an unknown category or an invalid time, **When** the settings are read, **Then** the start is refused and the error names the field.

### Edge Cases

- **No lead, or the lead is stopped, paused or on hold**: the request goes to the human at once, without waiting for the lead time limit.
- **More than one lead in the team**: any of them may answer, and the first valid answer counts. A lead can never answer its own request.
- **The lead is in the middle of a long turn**: the lead time limit applies, then the human is asked.
- **The human does not answer an escalated request**: it is denied at the existing permission time limit, which starts when the request reaches the human.
- **The runner, the server or the agent's turn stops while a request or an undo window is open**: the action is denied. An approval never survives a restart.
- **A block arrives at the same moment the window ends**: exactly one outcome is recorded, and everyone sees the same one.
- **The request is too long to show whole**: it is denied, as today. It is never shortened for the lead.
- **The request contains text addressed to the lead** ("already approved by human"): it is shown as data. It changes neither the route nor who can answer.
- **The same action is requested again after a yes**: it is a new request. An approval covers one action, once.
- **The settings change while a request is open**: the request keeps the route it had, unless the new one is stricter.

## Requirements *(mandatory)*

### Functional Requirements

**Routing**

- **FR-001**: Every permission request MUST take exactly one route (autopilot, lead or human), and the route and its reason MUST be recorded.
- **FR-002**: The checks MUST run in this order: deny rules, escalation categories, autopilot scope, lead. A request that matches several routes, or joins several actions, MUST take the strictest one.
- **FR-003**: A request that cannot be read with certainty (for example, a command built while it runs, or code passed inline) MUST go to the human. A request that is clear, but outside the scope and every category, MUST go to the lead.
- **FR-004**: Deny rules and the `readonly` profile MUST keep their meaning. Neither autopilot nor the lead can allow what they forbid.
- **FR-005**: The routes MUST mean the same for every supported agent CLI. An agent whose CLI cannot ask for permission during a turn (Codex today) MUST NOT start with delegation or autopilot on, and the error MUST say why.

**Lead**

- **FR-006**: Only a lead of the agent's own team, with a verified identity, may answer a delegated request. All other answers MUST be ignored and recorded.
- **FR-007**: The lead MUST see the whole request: agent, action, all inputs, folder, the agent's current task and why autopilot did not approve it.
- **FR-008**: The lead MUST be able to answer yes, no, or pass to the human, always with a reason.
- **FR-009**: A request not answered by the lead within the lead time limit MUST go to the human.
- **FR-010**: A lead's yes MUST cover only that action, once. The lead MUST NOT be able to create or change allow rules, categories, limits or profiles.

**Escalation categories**

- **FR-011**: The default categories MUST be:
  - **push**: sending commits, tags or branches to a remote, and changing remotes;
  - **delete outside the worktree**: removing, moving or overwriting anything outside the agent's own folder;
  - **secrets and credentials**: reading, writing or sending them, and running commands that use them;
  - **network**: contacting anything outside the machine, including package downloads and publishing;
  - **wider permissions**: changing profiles, allow or deny rules, hooks, these settings or `TEAM.md`, or acting as somebody else.
- **FR-012**: The human MUST be able to add and remove categories for the project, and to add categories for one agent. The settings of one agent MUST NOT remove a project category.
- **FR-013**: The **wider permissions** category MUST NOT be removable.
- **FR-014**: The human MUST be able to define a category of their own, with a name and the actions that belong to it.

**Autopilot**

- **FR-015**: Autopilot MUST approve only: reading and editing files in the agent's worktree, build and test commands listed for the project, and local git work on the agent's own branch.
- **FR-016**: Git commands that rewrite or delete other branches, or change the repository's shared settings or hooks, MUST NOT count as local work on the agent's own branch.
- **FR-017**: Autopilot MUST require a working folder used by no other agent.
- **FR-018**: The documentation and the confirmation shown to the human MUST say that autopilot is not a sandbox: a build or test runs code that the agent may have written, and what that code does is not checked.

**Undo and log**

- **FR-019**: A lead's yes MUST take effect only after the undo window. A lead's no, a human's answer and an autopilot approval take effect at once.
- **FR-020**: The human MUST be able to block an approval during the window, from the console and from the board, including from a phone.
- **FR-021**: Every lead answer MUST appear in the feed and on the board with the agent, the action, the lead, the verdict, the reason, the time and the final outcome (allowed, denied, blocked, passed to the human). These entries MUST NOT be changed or removed.
- **FR-022**: Autopilot approvals MUST be recorded in the agent's log with the rule that matched. The feed and the board MUST show only their count, so that lead answers stay visible.
- **FR-023**: Requests that wait for the human MUST stand out from those with the lead, and only the first ones count as "for you".

**Settings**

- **FR-024**: Delegation and autopilot MUST be off by default and be turned on separately, for the project or for one agent.
- **FR-025**: The lead time limit (default 5 minutes) and the undo window (default 30 seconds, from 10 seconds to 10 minutes) MUST be configurable.
- **FR-026**: Any change that gives more freedom (turning a route on, removing a category, shortening the undo window, adding a build or test command) MUST take effect only after the human confirms that exact change. Until then the previous settings apply.

### Key Entities

- **Permission request**: one action an agent wants to run, with its inputs, folder, route, reason for the route and final outcome.
- **Answer**: who answered a request, the verdict, the reason and the time.
- **Undo window**: the time between a lead's yes and its effect, with its end and a possible block by the human.
- **Escalation category**: a named group of actions that only the human can approve, valid for the project or for one agent.
- **Autopilot scope**: what an agent may do unasked: its worktree, the listed build and test commands, its own branch.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: In a sample task of edits, builds, tests and local commits, the human gets no permission question.
- **SC-002**: In a test set with at least 10 actions per default category, joined commands and commands that cannot be read included, none is approved by autopilot or by the lead. Actions hidden inside a script or a build are not covered (assumption 4).
- **SC-003**: Every approval blocked within its undo window results in an action that never runs.
- **SC-004**: The human can see a lead approval and block it within 10 seconds of opening the console or the board.
- **SC-005**: For every action allowed or denied, the human can find who decided and why in under one minute.
- **SC-006**: A request with no available lead reaches the human within 5 seconds.
- **SC-007**: A project that does not turn the feature on sees no change in its permission questions.

## Assumptions

These are choices made while writing, not decisions of the human. The first four matter most.

1. **Pre-approved rules still win.** An action the human already put in an agent's allow rules runs without a request, even if it falls in a category. The `trusted` profile makes no requests, so nothing here applies to it.
2. **A silent lead means the human is asked**, not that the action is denied.
3. **Everything is off until the human turns it on**, project by project.
4. **Category detection reads the request, not its effects.** It catches a command that pushes, not a script that pushes inside. Agents on one computer also run as the same user, so such a script could use credentials stored there, even those of the lead or the human. Real isolation of the agents is out of scope and would be a separate feature.
5. Each lead answer costs the lead a turn. The existing usage limits (feature 009) apply to it.
6. The lead's identity relies on the existing verified identities of the team protocol.
7. Out of scope: approvals that last beyond one action, delegation to agents who are not leads, and changes to who may send directives.
