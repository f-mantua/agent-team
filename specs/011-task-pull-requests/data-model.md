# Data model: pull requests on tasks

Two migrations, one for each slice that needs it: `0008_task_released.sql` adds the column `released_at` to `tasks`, and
`0009_pull_requests.sql` adds new tables. No task state is added.

## PullRequest

Once per project and address.

| Field | Notes |
|---|---|
| projectId, id | Key. The id is a ULID |
| url | Normalized address, unique in the project |
| repository, number | For github.com only, for example `f-mantua/agent-team` and 51. Null for other hosts |
| state | `unchecked`, `open`, `draft`, `merged`, `closed` |
| mergeCommit, mergedAt | Only when merged |
| checkedAt | Last successful reading, server time |
| problem | `notFound` when the last reading found no such PR or no access; else null |

**Address rules** (`PullRequestAddress`, FR-003):

- https, at most 500 characters, no user name or password, no control characters, spaces, quotes or angle brackets.
- On github.com the path must start with `/{owner}/{repo}/pull/{number}`. Owner and repo are letters, digits, `.`, `_` and `-`, but neither is `.` or `..`. The rest of the path, the query and the fragment are dropped, and owner and repo are lower case, so two forms of one PR are equal.
- On another host the address is kept as written, without the fragment.

**State changes**: a report can move `unchecked`, `open`, `draft` and `closed` to any state except `unchecked`. `merged` is
final: later reports about it are ignored.

## TaskPullRequest (link)

projectId, taskId, pullRequestId (key), linkedBy, linkedAt. At most 20 for a task. Removing a link deletes the row; the
history keeps who added and who removed it. A PR with no link left is kept but not read any more.

## PullRequestCheckStatus

One row per project.

| Field | Notes |
|---|---|
| periodic | The human's switch, false by default |
| lastSuccessAt | Last check that reached GitHub |
| lastAttemptAt, lastBy | Last check, and who ran it |
| lastProblem | `unreachable`, `signedOut`, `ghMissing`, `unexpected`, or null |

`upToDate` is computed: true when no linked GitHub PR is `unchecked`, `open` or `draft`, or when `lastSuccessAt` is at most
15 minutes old.

## Task

One new stored field. The states and their moves do not change.

| Field | Notes |
|---|---|
| releasedAt | Column `released_at`, text, null by default. Set only on a task in done |

**The mark counts** when the task is in done and `releasedAt` is not earlier than its last change of state. The second half
is needed only after an older server was used: that server reopens a task without clearing a column it does not know. One
function applies the rule, and an outdated mark is never shown or sent.

| What happens | Effect |
|---|---|
| Released by hand | Only in done, else `invalid_transition`. Repeating it changes nothing |
| Released by a merge, task in done | The mark is set |
| Released by a merge, task in review | The task moves to done and the mark is set, in one write |
| Reopened (done to todo) | The mark is cleared |
| Assigned to somebody else | The mark stays |
| Merge while the task is in todo, doing or blocked | Nothing |

Computed for each task with links, never stored:

- `pullRequests`: its PRs with their state, merge commit and time;
- `mergeStatus`, the first that applies:

| Value | When |
|---|---|
| `needsHuman` | A linked PR is `closed` or has a problem, and the task is not released |
| `mergedNotReleased` | All linked PRs are merged, and the task is not released |
| `waitingForMerge` | The task is in done and not released, a linked PR is `open` or `unchecked`, and none is a `draft` |
| absent | Otherwise |

"Hide finished" on the board never hides a task whose `mergeStatus` is present.

## History and events

| What happened | History entry | Event |
|---|---|---|
| Link | state unchanged, reason `linked PR <address>` | `task.updated` |
| Removal | state unchanged, reason `removed PR <address>` | `task.updated` |
| Released by a merge | reason `released: <repository>#<number> merged as <short commit>`, one entry for each PR; the author is who ran the check. From review, the first entry is the move to done | `task.updated` |
| Released by hand | state unchanged, reason `released by hand`, with the author | `task.updated` |
| PR state changed | none | `pullrequest.updated` |
| Check status changed (problem appeared or ended, switch) | none | `pullrequest.check` |

A successful check that changes no state only updates `lastSuccessAt`. It records no event, so repeated checks leave no trace
(SC-004). The board reads the new time with its normal refresh.

## Recording a report (one write)

1. Update the check status.
2. For each reported PR that is known, linked and not merged: store its state.
3. For each PR that became merged now: for each linked task in review or done whose PRs are all merged, release it.

This uses the task as it is inside the write, so a person's earlier move always counts.

## Going back to an older server

Checked in the code of main `51fc89d`; a test keeps it true (tasks.md).

| What an older server meets | What it does |
|---|---|
| Migrations 0008 and 0009 already applied | `MigrationRunner` applies only the ones it has; it does not look at others |
| The column `released_at` | Tasks are read, inserted and updated with named columns, so it is ignored and keeps its value |
| The new tables, which refer to `projects` and `tasks` | They could only stop a deletion, and nothing deletes projects or tasks |
| History entries with an unchanged state and a reason | Already used today for assignments |
| Messages with version 2.1 | The version is stored and returned as text |
