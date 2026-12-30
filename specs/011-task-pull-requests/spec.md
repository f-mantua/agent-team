# Feature Specification: Pull requests on tasks

**Feature Branch**: `docs/t88-pr-link-spec` (spec only)

**Created**: 2026-12-30

**Status**: Draft, waiting for the human's decisions (no code before them)

**Input**: T-88, "Link a PR to its tasks: show it on the board, and close the tasks after the merge without using tokens"

## Summary

The human cannot see on the board that a task is finished and its pull request (PR) waits for a merge, and after the
merge nobody updates the task. This feature:

1. links PRs to tasks, and shows on the board which ones wait for the human's merge;
2. notices the merge with plain code, never with a model turn, and moves the finished tasks to done.

No new task status is added: "waiting for merge" is a mark on a task in review.

## Decisions for the human

The spec is written with the recommended answers. Another answer changes only the requirements named.

| # | Question | Recommended | Why | Changes |
|---|---|---|---|---|
| 1 | How is a merge noticed? | **d, then a**: first a command that checks all linked PRs, then the same check run periodically on the user's PC | No new credential, no public address, works with private repositories. The command is useful alone, and the periodic check only calls it | FR-014 to FR-016 |
| 2 | Which tasks does a merge close? | **Only tasks in review**. A task in todo, doing or blocked is not moved, and is shown to the human as "merged, not closed" | A task delivered in slices is in doing when its first PR is merged: closing it would hide the remaining work | FR-018, FR-020 |
| 3 | Is the periodic check on from the start? | **Off until the human turns it on**, once per project | It contacts GitHub in the background with the human's own sign-in | FR-016 |

The options for decision 1, compared in full in [research.md](research.md):

| Option | Works without runners | Private repository | New credential | Public address | Delay after a merge |
|---|---|---|---|---|---|
| a. Periodic check on the user's PC, with its GitHub sign-in | No | Yes | No | No | Minutes |
| b. The server asks GitHub | Yes | Only with a token in the server, which T-88 forbids | Yes, if private | No | Minutes |
| c. GitHub calls the server (webhook) | Yes | Yes | Yes, a shared secret | Yes | Seconds |
| d. A command that checks all linked PRs | Yes, but somebody runs it | Yes | No | No | Until it is run |

## User Scenarios & Testing *(mandatory)*

### User Story 1 - See what waits for my merge (Priority: P1)

An agent, or the human, links a PR to the tasks it covers. The human opens the board and sees which tasks are finished
and which PRs wait for a merge, each with a link.

**Why this priority**: it answers "is it finished, and is it my turn?", and is useful without any automatic check.

**Independent Test**: link one PR to four tasks in review. The four cards show it, and one list shows that PR once with
its four tasks.

**Acceptance Scenarios**:

1. **Given** a task in review, **When** an agent links an open PR to it, **Then** the card and the detail say "waiting for merge" with a link to the PR.
2. **Given** a task in review with no PR, **When** the human looks at the board, **Then** it looks as today, clearly different from one that waits for a merge and from one that is done.
3. **Given** one PR linked to four tasks, **When** the human opens the list of PRs waiting for a merge, **Then** the PR is there once, with the four tasks.
4. **Given** a task with two PRs, one merged and one open, **When** the human opens the detail, **Then** both are there, each with its own state, and the task waits for a merge.
5. **Given** an address that is not https, or contains markup or a user name, **When** somebody links it, **Then** it is refused, the error says why, and the task does not change.
6. **Given** a wrong link, **When** somebody removes it, **Then** the mark disappears and the history shows who linked and who removed it.
7. **Given** a task in doing with an open PR, **When** the human looks at the board, **Then** the PR is shown, but the task is not marked as waiting for merge.

---

### User Story 2 - Merged work closes itself when I ask for a check (Priority: P1)

After merging, the human runs one command. Every task finished by a merged PR moves to done.

**Why this priority**: it ends the manual clean-up, and is the part the periodic check builds on.

**Independent Test**: with a simulated GitHub, merge a PR linked to two tasks in review and run the check twice. Both
tasks are done after the first run, the second changes nothing, and no agent received a message.

**Acceptance Scenarios**:

1. **Given** a task in review whose only PR was merged, **When** the check runs, **Then** the task is done, and the history shows the PR, the merge commit and that it was automatic.
2. **Given** a task in review with two PRs, **When** only one is merged, **Then** the task stays in review; **When** the second is merged too, **Then** it is done.
3. **Given** a PR closed without a merge, **When** the check runs, **Then** its tasks do not move and are shown as needing the human.
4. **Given** a merge already recorded, **When** the check runs again, **Then** no task, history or event changes.
5. **Given** a task closed automatically and then reopened, **When** the check runs again, **Then** the same merge does not close it a second time.
6. **Given** a task in doing or blocked whose PR was merged, **When** the check runs, **Then** the task does not move and is shown as "merged, not closed".
7. **Given** GitHub is not reachable, or nobody is signed in, **When** the check runs, **Then** it says so, moves nothing, and the board says since when the state is not up to date.

---

### User Story 3 - It happens without me (Priority: P2)

With the periodic check on, merged work closes itself within minutes. After the PC was off, it catches up at the next
start.

**Why this priority**: it removes the last manual step, but needs story 2.

**Independent Test**: turn the check on, merge a PR while nothing runs, start the team. The task is done after the first
check, with no model turn and no message.

**Acceptance Scenarios**:

1. **Given** the check is on and the team runs on the PC, **When** a linked PR is merged, **Then** its tasks are closed within 10 minutes.
2. **Given** PRs merged while the PC was off, **When** the team starts, **Then** the first check records all of them.
3. **Given** several agents run on the same PC, **When** a check is due, **Then** it is made once, not once per agent.
4. **Given** no linked PR is open, **When** a check is due, **Then** GitHub is not contacted.
5. **Given** nothing has checked for a while, **When** the human opens the board, **Then** it says when the state was last known.
6. **Given** the check is off, **When** the team runs, **Then** GitHub is contacted only by the command of story 2.

### Edge Cases

- **Merged before it was linked**: the next check records the merge like any other, so a task in review is closed.
- **A task goes to review with only PRs merged earlier** (the next slice is ready, its PR not linked yet): it is not closed. Only a merge recorded while the task is in review closes it.
- **A closed PR is reopened**: the command sees it and it counts as open again. The periodic check reads only open PRs, so it does not notice.
- **A draft PR**: it is shown as a draft, and does not wait for a merge.
- **A PR that GitHub does not show** (deleted, or no access): that PR says it could not be checked. The others are checked normally.
- **Two checks at once, or somebody moves the task meanwhile**: the merge is recorded once, and a person's move is never overwritten.
- **A PR on another host**: it can be linked and is shown as "not checked automatically". Its tasks are closed by hand.
- **The same PR written in two ways** (its files page, a trailing slash): it is one PR.

## Requirements *(mandatory)*

### Functional Requirements

**Linking**

- **FR-001**: Agents and the human MUST be able to link a PR to one or more tasks, and to remove a link, from the CLI and from MCP with the same result.
- **FR-002**: A PR MUST be linkable to several tasks, and a task to several PRs. Linking the same PR again MUST change nothing.
- **FR-003**: Only https addresses without credentials, control characters or markup MUST be accepted. Every other address MUST be refused with the reason.
- **FR-004**: An address, and everything received from GitHub, MUST be treated as untrusted data: shown as plain text, never as markup, and never run as part of a command line.
- **FR-005**: Linking and removing MUST appear in the task's history with author and time. They MUST NOT change the task's status or send a message.
- **FR-006**: A task without a PR MUST look and work exactly as today, on every surface.

**Showing**

- **FR-007**: A task in review MUST be marked "waiting for merge" when it has at least one open PR, and no linked PR is a draft, closed without a merge, or impossible to check. A PR linked but not checked yet counts as open.
- **FR-008**: The card and the detail MUST show the mark, and each PR with its state (not checked yet, open, draft, merged, closed without merge, could not be checked) and a link. The difference MUST NOT rely on colour alone.
- **FR-009**: The human MUST be able to see in one place, on the board and in the CLI, all PRs waiting for a merge, each once with its tasks.
- **FR-010**: The same place MUST show what needs the human: PRs closed without a merge, and tasks "merged, not closed".
- **FR-011**: The board MUST show when the state of the PRs was last checked successfully. While a linked PR that can be checked is open and that time is missing or more than 15 minutes old, it MUST say that the state is not up to date.

**Noticing a merge**

- **FR-012**: A merge MUST be noticed by plain code. The feature MUST NOT start a model turn, and MUST NOT send any agent a message about a PR.
- **FR-013**: A check MUST read only the state of the linked PRs, whether they are drafts, and the merge commit and time. It MUST NOT change anything on GitHub.
- **FR-014**: One command MUST check all linked PRs of the project that are not merged yet, and say what changed.
- **FR-015**: The check MUST run on the user's PC with the GitHub sign-in already there. No GitHub credential may reach the server, the board, a message or a log, not even inside an error text.
- **FR-016**: The human MUST be able to turn a periodic check on and off for the project; it is off by default. While on, it MUST run at the start of the team and then every 5 minutes, once per PC, as long as an agent's runner or the console runs there. No agent may turn it on.
- **FR-017**: A check MUST NOT contact GitHub when it has no PR to read (the command reads those not merged yet, the periodic check only the open ones), and MUST contact only GitHub, whatever address was linked.

**Closing**

- **FR-018**: When a merge is recorded for a task in review and all its PRs are merged, the task MUST move to done.
- **FR-019**: The history of that move MUST show the PRs, the merge commits, that it was automatic, and who ran the check.
- **FR-020**: A task in todo, doing or blocked MUST NOT be moved by a merge. A PR closed without a merge MUST NOT move any task.
- **FR-021**: A merge MUST be recorded once. Repeating a check, or running two at once, MUST NOT add history or events, nor close again a task that somebody reopened.
- **FR-022**: When GitHub cannot be reached, refuses the sign-in or answers something unexpected, nothing MUST be moved, and the last known state MUST stay visible with its time.
- **FR-023**: The rule that closes a task MUST be the same whatever reports the merge, so that another way of noticing it can be added later.

### Relation to T-61 (task closing status)

- The two are independent: either can be built first, and neither needs the other.
- T-61 shows what is missing to close a task and leaves GitHub out. This feature supplies one line of that list, "PR not merged yet", and never sets the verdicts, the test result or the current commit of T-61.
- A merge closes a task in review even when T-61's list has open lines, since T-61 decided that nothing blocks a move. The human who merged has decided.
- "Merged, not closed" tasks are closed by hand. T-61's closing from any state with a reason makes that one step; until then the usual moves apply.
- Whichever is built second uses the other's place in the task detail, instead of adding a second one.

### Key Entities

- **Pull request**: an address, known once per project, with its last known state, the merge commit and time once merged, and when it was last checked.
- **Link**: connects a pull request and a task, with who added it and when.
- **Check**: one reading of the linked pull requests: when, by whom, and whether it succeeded.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: The human finds every PR that waits for a merge within 10 seconds of opening the board.
- **SC-002**: With the periodic check on and the team running, 95% of merges close their finished tasks within 10 minutes, and no task stays in review because nobody updated it.
- **SC-003**: From merge to done, there are no model turns and no messages to agents.
- **SC-004**: Ten checks in a row after a merge leave the same tasks, history and events as one.
- **SC-005**: No task is ever moved while GitHub cannot be reached, and the board says so within 15 minutes.
- **SC-006**: A search of the server's data, the board and all logs, after successful and failed checks, finds no GitHub credential.
- **SC-007**: A project that links no PR sees no change and causes no contact with GitHub.

## Assumptions

These are choices made while writing, not decisions of the human.

1. **"In review" means that the work is finished.** An agent that opens a PR before the review ends can keep it a draft, or link it after the review: only then does the board say "waiting for merge".
2. **A report of a merge is trusted like any other change to a task.** Any agent can already move a task from review to done, so a false report gives it no new power, and the history names who made it.
3. Only PRs on github.com are checked. Its enterprise servers and other hosts are not.
4. The PR's title is not read or shown: the titles of its tasks are enough, and it is less untrusted text.
5. A PR mentioned in a message or in the references of an older task does not become a link by itself.
6. Linking from the board page is not part of this version. The human uses the CLI.
7. New optional fields and operations are a compatible change to the protocol, written in `docs/protocol/` before the code.
8. Out of scope: opening or merging PRs, deleting branches, reading reviews or CI results.

## Slices

| Slice | Content | Needs |
|---|---|---|
| 1 | Story 1: links, marks and the list | Nothing |
| 2 | Story 2: the check command and the automatic closing (option d) | Slice 1 |
| 3 | Story 3: the periodic check (option a) | Slice 2 |
