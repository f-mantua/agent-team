# Feature Specification: Pull requests on tasks

**Feature Branch**: `docs/t88-pr-link-spec` (spec only)

**Created**: 2026-12-30

**Status**: Draft. On 2026-12-30 the human accepted decisions 1 to 3 and chose decision 4: a mark named Released, not a new state. The architect reviews the changed plan before any code is written.

**Input**: T-88, "Link a PR to its tasks: show it on the board, and close the tasks after the merge without using tokens"

## Summary

The human cannot see on the board that a task is finished and its pull request (PR) waits for a merge, and after the
merge nobody updates the task. This feature:

1. links PRs to tasks, and shows on the board which ones wait for the human's merge;
2. notices the merge with plain code, never with a model turn, and marks the finished tasks as **Released**.

| On the board | Meaning | Who does it |
|---|---|---|
| review | The team is checking the work | The agent, as today |
| done | The work is finished and approved. With an open PR, it waits for the human's merge | The team, as today |
| done, **Released** (new mark) | The PR is merged: nothing is left to do. The board shows these tasks apart | Plain code, or a person or an agent by hand |

A task without a PR ends in done, as today. It is released only if somebody marks it.

## Decisions

| # | Question | Decision | Why | Requirements |
|---|---|---|---|---|
| 1 | How is a merge noticed? | **d, then a**: first a command that checks all linked PRs, then the same check run periodically on the user's PC | No new credential, no public address, works with private repositories. The command is useful alone, and the periodic check only calls it | FR-014 to FR-016 |
| 2 | Which tasks does a merge release? | **Only tasks in review or done**. A task in todo, doing or blocked does not change, and is shown to the human as "PR merged, task not released" | A task delivered in slices is in doing when its first PR is merged: closing it would hide the remaining work | FR-018, FR-020 |
| 3 | Is the periodic check on from the start? | **Off until the human turns it on**, once per project | It contacts GitHub in the background with the human's own sign-in | FR-016 |
| 4 | What comes after done? | **A mark, Released, on the task in done** (chosen by the human). Not a new state | The board gets lighter, and done alone says "finished, still to be merged". Older servers, CLIs and runners ignore the mark and see done, so going back to an older version needs no backup | FR-007, FR-018, FR-024 to FR-027 |

The human accepted decision 2 as "only tasks in review", before anything after done was proposed. Done is added
because it is the usual state before a merge. Review stays, for a PR merged before anybody moved its task to done: that
task moves to done and is released in one step.

The options for decision 1, compared in full in [research.md](research.md):

| Option | Works without runners | Private repository | New credential | Public address | Delay after a merge |
|---|---|---|---|---|---|
| a. Periodic check on the user's PC, with its GitHub sign-in | No | Yes | No | No | Minutes |
| b. The server asks GitHub | Yes | Only with a token in the server, which T-88 forbids | Yes, if private | No | Minutes |
| c. GitHub calls the server (webhook) | Yes | Yes | Yes, a shared secret | Yes | Seconds |
| d. A command that checks all linked PRs | Yes, but somebody runs it | Yes | No | No | Until it is run |

## User Scenarios & Testing *(mandatory)*

### User Story 1 - See what waits for my merge (Priority: P1)

An agent, or the human, links a PR to the tasks it covers. The human opens the board and sees which tasks are finished,
and which PRs wait for a merge, each with a link.

**Why this priority**: it answers "is it finished, and is it my turn?", and is useful without any automatic check.

**Independent Test**: link one PR to four tasks in done. The four cards show it, and one list shows that PR once with
its four tasks.

**Acceptance Scenarios**:

1. **Given** a task in done, **When** an agent links an open PR to it, **Then** the card and the detail say "waiting for merge" with a link to the PR.
2. **Given** one task in review, one in done with an open PR, one in done without a PR and one released, **When** the human looks at the board, **Then** the four are clearly different.
3. **Given** one PR linked to four tasks in done, **When** the human opens the list of PRs waiting for a merge, **Then** the PR is there once, with the four tasks.
4. **Given** a task in done with two PRs, one merged and one open, **When** the human opens the detail, **Then** both are there, each with its own state, and the task waits for a merge.
5. **Given** an address that is not https, or contains markup or a user name, **When** somebody links it, **Then** it is refused, the error says why, and the task does not change.
6. **Given** a wrong link, **When** somebody removes it, **Then** the mark disappears and the history shows who linked and who removed it.
7. **Given** a task in doing or review with an open PR, **When** the human looks at the board, **Then** the PR is shown, but the task is not marked as waiting for merge.
8. **Given** a task in done whose PR was merged, **When** somebody marks it Released by hand, **Then** it leaves the list, and the history shows who marked it.
9. **Given** ten released tasks, **When** the human opens the board, **Then** they do not fill the done column: their number is visible, and one action shows them.

---

### User Story 2 - Merged work is released when I ask for a check (Priority: P1)

After merging, the human runs one command. Every task finished by a merged PR is released.

**Why this priority**: it ends the manual clean-up, and is the part the periodic check builds on.

**Independent Test**: with a simulated GitHub, merge a PR linked to one task in done and one in review, and run the check
twice. Both tasks are in done and released after the first run, the second changes nothing, and no agent received a message.

**Acceptance Scenarios**:

1. **Given** a task in done, or still in review, whose only PR was merged, **When** the check runs, **Then** the task is in done and released, and the history shows the PR, the merge commit and that it was automatic.
2. **Given** a task in done with two PRs, **When** only one is merged, **Then** the task is not released; **When** the second is merged too, **Then** it is.
3. **Given** a PR closed without a merge, **When** the check runs, **Then** its tasks do not move and are shown as needing the human.
4. **Given** a merge already recorded, **When** the check runs again, **Then** no task, history or event changes.
5. **Given** a released task that is reopened and later reaches done again, **When** the check runs, **Then** it has no mark, and the old merge does not release it a second time.
6. **Given** a task in doing or blocked whose PR was merged, **When** the check runs, **Then** the task does not change and is shown as "PR merged, task not released".
7. **Given** GitHub is not reachable, or nobody is signed in, **When** the check runs, **Then** it says so, changes no task, and the board says since when the state is not up to date.

---

### User Story 3 - It happens without me (Priority: P2)

With the periodic check on, tasks follow their PRs within minutes. After the PC was off, they catch up at the next start.

**Why this priority**: it removes the last manual step, but needs story 2.

**Independent Test**: turn the check on, merge a PR while nothing runs, start the team. The task is released after the
first check, with no model turn and no message.

**Acceptance Scenarios**:

1. **Given** the check is on and the team runs on the PC, **When** a linked PR is merged, **Then** its finished tasks are released within 10 minutes.
2. **Given** PRs merged while the PC was off, **When** the team starts, **Then** the first check records all of them.
3. **Given** several agents run on the same PC, **When** a check is due, **Then** it is made once, not once per agent.
4. **Given** no linked PR is open, **When** a check is due, **Then** GitHub is not contacted.
5. **Given** nothing has checked for a while, **When** the human opens the board, **Then** it says when the state was last known.
6. **Given** the check is off, **When** the team runs, **Then** GitHub is contacted only by the command of story 2.

### Edge Cases

- **Merged before it was linked**: the next check records the merge like any other, so a task in review or done is released.
- **A task reaches review or done with only PRs merged earlier** (the next slice is ready, its PR not linked yet): it is not released by itself, because only a merge recorded while the task is in review or done does that. It is shown as "PR merged, task not released".
- **A task was in done before this feature**: it stays there without the mark. Nothing is converted. Several can be marked by hand with one command.
- **The board hides finished tasks**: a task in done that waits for a merge is not hidden with them.
- **A task depends on a released one**: it is in done, so it counts as finished, as today.
- **The server goes back to an older version, and later forward again**: the older one shows released tasks as done. Afterwards the marks are still there, except on tasks that were reopened meanwhile.
- **A closed PR is reopened**: the command sees it and it counts as open again. The periodic check reads only open PRs, so it does not notice.
- **A draft PR**: it is shown as a draft, and does not wait for a merge.
- **A PR that GitHub does not show** (deleted, or no access): that PR says it could not be checked. The others are checked normally.
- **Two checks at once, or somebody moves the task meanwhile**: the merge is recorded once, and a person's move is never overwritten.
- **A PR on another host**: it can be linked and is shown as "not checked automatically". Its tasks are released by hand.
- **The same PR written in two ways** (its files page, a trailing slash): it is one PR.

## Requirements *(mandatory)*

### Functional Requirements

**Linking**

- **FR-001**: Agents and the human MUST be able to link a PR to one or more tasks, and to remove a link, from the CLI and from MCP with the same result.
- **FR-002**: A PR MUST be linkable to several tasks, and a task to several PRs. Linking the same PR again MUST change nothing.
- **FR-003**: Only https addresses without credentials, control characters or markup MUST be accepted. Every other address MUST be refused with the reason.
- **FR-004**: An address, and everything received from GitHub, MUST be treated as untrusted data: shown as plain text, never as markup, and never run as part of a command line.
- **FR-005**: Linking and removing MUST appear in the task's history with author and time. They MUST NOT change the task's state or send a message.
- **FR-006**: A task without a PR MUST work exactly as today, on every surface.

**Showing**

- **FR-007**: A task in done MUST be marked "waiting for merge" when it has at least one open PR, and no linked PR is a draft, closed without a merge, or impossible to check. A PR linked but not checked yet counts as open.
- **FR-008**: The card and the detail MUST show the mark, and each PR with its state (not checked yet, open, draft, merged, closed without merge, could not be checked) and a link. The difference MUST NOT rely on colour alone.
- **FR-009**: The human MUST be able to see in one place, on the board and in the CLI, all PRs waiting for a merge, each once with its tasks.
- **FR-010**: The same place MUST show what needs the human: PRs closed without a merge, and tasks not released although all their PRs are merged ("PR merged, task not released").
- **FR-011**: The board MUST show when the state of the PRs was last checked successfully. While a linked PR that can be checked is open and that time is missing or more than 15 minutes old, it MUST say that the state is not up to date.

**Noticing a merge**

- **FR-012**: A merge MUST be noticed by plain code. The feature MUST NOT start a model turn, and MUST NOT send any agent a message about a PR.
- **FR-013**: A check MUST read only the state of the linked PRs, whether they are drafts, and the merge commit and time. It MUST NOT change anything on GitHub.
- **FR-014**: One command MUST check all linked PRs of the project that are not merged yet, and say what changed.
- **FR-015**: The check MUST run on the user's PC with the GitHub sign-in already there. No GitHub credential may reach the server, the board, a message or a log, not even inside an error text.
- **FR-016**: The human MUST be able to turn a periodic check on and off for the project; it is off by default. While on, it MUST run at the start of the team and then every 5 minutes, once per PC, as long as an agent's runner or the console runs there. No agent may turn it on.
- **FR-017**: A check MUST NOT contact GitHub when it has no PR to read (the command reads those not merged yet, the periodic check only the open ones), and MUST contact only GitHub, whatever address was linked.

**Releasing**

- **FR-018**: When a merge is recorded for a task in review or done and all its PRs are merged, the task MUST be marked Released. A task in review MUST move to done in the same step.
- **FR-019**: The history MUST show the PRs, the merge commits, that it was automatic, and who ran the check.
- **FR-020**: A task in todo, doing or blocked MUST NOT be changed by a merge. A PR closed without a merge MUST NOT change any task.
- **FR-021**: A merge MUST be recorded once. Repeating a check, or running two at once, MUST NOT add history or events, nor release again a task that somebody reopened.
- **FR-022**: When GitHub cannot be reached, refuses the sign-in or answers something unexpected, no task MUST change, and the last known state MUST stay visible with its time.
- **FR-023**: The rule that releases a task MUST be the same whatever reports the merge, so that another way of noticing it can be added later.

**The mark Released**

- **FR-024**: Released MUST be a mark, with its time, on a task in done. It MUST NOT be a state. CLI, MCP, board and history MUST show it. Every rule about done MUST apply to a released task unchanged.
- **FR-025**: A person or an agent MUST be able to mark tasks in done as Released by hand, several at once. Reopening a task MUST remove the mark. Marking MUST NOT send a message.
- **FR-026**: The board MUST show released tasks apart from the others in done. By default it MUST show only how many they are, and list them, latest first, with one action. A task in done that waits for a merge MUST stay visible when finished tasks are hidden.
- **FR-027**: An older CLI, runner or server MUST keep working, and see a released task as a task in done. Going back to an older server MUST NOT need a backup.

### Relation to T-61 (task closing status)

- The two are independent: either can be built first, and neither needs the other.
- T-61 shows what is missing to close a task and leaves GitHub out. This feature supplies one line of that list, "PR not merged yet", and never sets the verdicts, the test result or the current commit of T-61.
- A merge releases a task even when T-61's list has open lines, since T-61 decided that nothing blocks closing a task. The human who merged has decided.
- T-61 also ends tasks "with a reason" (fixed elsewhere, no longer needed), shown differently from done. That is not Released. How the board shows the ways a task can end must be designed as one set, whichever is built first.
- Whichever is built second uses the other's place in the task detail, instead of adding a second one.

### Key Entities

- **Pull request**: an address, known once per project, with its last known state, the merge commit and time once merged, and when it was last checked.
- **Link**: connects a pull request and a task, with who added it and when.
- **Check**: one reading of the linked pull requests: when, by whom, and whether it succeeded.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: The human finds every PR that waits for a merge within 10 seconds of opening the board.
- **SC-002**: With the periodic check on and the team running, 95% of merges release their finished tasks within 10 minutes. A task whose PRs are all merged is either released or shown to the human.
- **SC-003**: From the merge to the mark Released, there are no model turns and no messages to agents.
- **SC-004**: Ten checks in a row after a merge leave the same tasks, history and events as one.
- **SC-005**: No task ever changes because of a merge while GitHub cannot be reached, and the board says so within 15 minutes.
- **SC-006**: A search of the server's data, the board and all logs, after successful and failed checks, finds no GitHub credential.
- **SC-007**: A project that links no PR causes no contact with GitHub, and its tasks end in done as before.
- **SC-008**: After going back to the previous server version and forward again, every task can be read in both, and no task was lost or changed.

## Assumptions

These are choices made while writing, not decisions of the human.

1. **Done means approved by the team.** Who moves a task from review to done does not change. If nobody does before the merge, the merge does it.
2. **A report of a merge is trusted like any other change to a task.** Any agent can move a task to done and release it by hand, so a false report gives it no new power, and the history names who made it.
3. **The mark is a new optional field**, so the protocol gets a minor version. Older clients ignore fields they do not know, as the protocol already demands. It is written in `docs/protocol/` before the code.
4. Only PRs on github.com are checked. Its enterprise servers and other hosts are not.
5. The PR's title is not read or shown: the titles of its tasks are enough, and it is less untrusted text.
6. A PR mentioned in a message or in the references of an older task does not become a link by itself.
7. Linking from the board page is not part of this version. The human uses the CLI.
8. Out of scope: opening or merging PRs, deleting branches, reading reviews or CI results.

## Slices

| Slice | Content | Needs |
|---|---|---|
| 1 | The mark Released, set by hand, and story 1: links, what waits for a merge, and the list | Nothing |
| 2 | Story 2: the check command and the automatic mark (option d) | Slice 1 |
| 3 | Story 3: the periodic check (option a) | Slice 2 |
