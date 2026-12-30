# Data model: pull requests on tasks

Migration `0008_pull_requests.sql`. Existing tables do not change: the task state is stored as text without a fixed
list, so `merged` needs no migration.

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

Stored fields do not change. New state: `merged`.

| From | By hand | By a merge |
|---|---|---|
| review | as today (done, doing, blocked) | merged |
| done | todo as today, **merged** | merged |
| merged | todo | - |
| todo, doing, blocked | as today | not moved |

Computed for each task with links, never stored:

- `pullRequests`: its PRs with their state;
- `mergeStatus`, the first that applies:

| Value | When |
|---|---|
| `needsHuman` | A linked PR is `closed` or has a problem, and the task is not in merged |
| `mergedStillOpen` | All linked PRs are merged, and the task is not in merged |
| `waitingForMerge` | The task is in done, and a linked PR is `open` or `unchecked`, and none is a `draft` |
| absent | Otherwise |

**Finished** means done or merged. One function says so. It is used by the open dependencies and by "hide finished", which
never hides a task whose `mergeStatus` is present.

## History and events

| What happened | History entry | Event |
|---|---|---|
| Link | state unchanged, reason `linked PR <address>` | `task.updated` |
| Removal | state unchanged, reason `removed PR <address>` | `task.updated` |
| Move by a merge | to merged, reason `automatic: <repository>#<number> merged as <short commit>`, one for each PR; the author is who ran the check | `task.updated` |
| Move by hand | to merged, with the author | `task.updated` |
| PR state changed | none | `pullrequest.updated` |
| Check status changed (problem appeared or ended, switch) | none | `pullrequest.check` |

A successful check that changes no state only updates `lastSuccessAt`. It records no event, so repeated checks leave no trace
(SC-004). The board reads the new time with its normal refresh.

## Recording a report (one write)

1. Update the check status.
2. For each reported PR that is known, linked and not merged: store its state.
3. For each PR that became merged now: for each linked task in review or done whose PRs are all merged, move it to merged.

The move uses the task as it is inside the write, so a person's earlier move always counts.
