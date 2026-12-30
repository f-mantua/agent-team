# Contract: pull requests on tasks (protocol 2.1)

## Version

- `protocolVersion` of new messages becomes `2.1`; the message schema accepts it beside the earlier ones.
- A client MAY send `Agent-Team-Protocol: MAJOR.MINOR` with each request. A missing or malformed header means 2.0.
- To a client below 2.1 the server writes `done` wherever a task state is `merged` (task, history, board view), and its filter `status=done` includes tasks in merged.
- A client below 2.1 that sets the state `merged` gets **426** `client_too_old`: "This version of team does not know the state 'merged'. Update team and try again."
- Events keep the real state in `data`: clients treat it as free data, not as a fixed list.
- The board page and MCP always come from the server itself, so they use 2.1. The page sends the header. A page opened before an update does not, and is treated as an older client until it is reloaded.

## REST

All under `/api/v2/projects/{projectId}`, with a session token. Board links may only read.

| Route | Body | Answer | Who |
|---|---|---|---|
| POST `/pull-requests/link` | `{ url, tasks: ["T-88"] }` | 200, the PR with its tasks | Any member |
| POST `/pull-requests/unlink` | `{ url, tasks: ["T-88"] }` | 200, the PR with its tasks | Any member |
| GET `/pull-requests` | - | 200, list and check status | Any member, board link |
| POST `/pull-requests/reports` | see below | 200, what changed | Any member |
| PUT `/pull-requests/periodic` | `{ on: true }` | 200, check status | The human's session only |

- Link and unlink accept 1 to 50 tasks and are all or nothing. Repeating them changes nothing and adds no history.
- The list has each linked PR once: `{ id, url, repository, number, state, problem, mergeCommit, mergedAt, checkedAt, tasks: [{ number, title, status, mergeStatus }] }`, and `check: { periodic, upToDate, lastSuccessAt, lastProblem }`.
- `TaskDto` gains `pullRequests` and `mergeStatus`, absent for a task without links.

**Report**: either results or a problem that stopped the check.

```json
{ "results": [ { "id": "01…", "state": "merged", "mergeCommit": "51fc89d…", "mergedAt": "2026-12-30T13:39:17Z" },
               { "id": "01…", "state": "notFound" } ] }
{ "problem": "signedOut" }
```

`state` is `open`, `draft`, `merged`, `closed` or `notFound`. `merged` needs a commit of 40 or 64 hexadecimal characters and a
time. The answer lists the PRs whose state changed and the tasks that moved. An unknown id is ignored.

| Error | Status | When |
|---|---|---|
| `validation_error` | 400 | Address, number of tasks or report not valid; `details.field` names the field |
| `task_not_found` | 404 | One of the tasks does not exist |
| `too_many_pull_requests` | 409 | A task would have more than 20 |
| `human_only` | 403 | An agent uses the switch |
| `client_too_old` | 426 | See Version |

## MCP

`link_pull_request(url, tasks)`, `unlink_pull_request(url, tasks)`, `list_pull_requests()`. Same results as REST.
`update_task_status` accepts `merged`. There is no tool for checks (see the plan's Complexity Tracking).

## CLI

| Command | Effect |
|---|---|
| `team task link <url> <task>...` | Link |
| `team task unlink <url> <task>...` | Remove |
| `team task move <task> merged` | Move by hand |
| `team pr list` | PRs waiting for a merge first, then what needs the human, then the rest; `--json` |
| `team pr check` | Read all linked PRs that are not merged, report, print what changed |
| `team pr periodic on\|off` | The human's switch |

- `team task …` is already among the commands an agent runs without asking, so linking causes no permission question. `team pr check` is not added there: it uses the human's GitHub sign-in.
- `team pr check` exits 0 when GitHub was read, even if nothing changed, and 1 with a clear reason when it was not.

## Reading GitHub

One process for each PR, never through a shell, at most 4 at once and 15 seconds each:

```text
gh api -i --hostname github.com repos/{owner}/{repo}/pulls/{number}
```

- `gh` is found on PATH as the agent CLIs are. A batch launcher is refused, as for them.
- `GH_PROMPT_DISABLED=1` and `NO_COLOR=1` are set, and `GH_DEBUG` is emptied, because debug output can contain credentials.
- From the answer only these are read: the HTTP status, `state`, `draft`, `merged`, `merged_at`, `merge_commit_sha`. The commit is used only when `merged` is true, since GitHub also fills it for open PRs.

| Outcome | Meaning |
|---|---|
| 200 with the expected fields | A result: merged, closed, draft or open, in this order |
| 404 | `notFound` for this PR; the others go on |
| 401 | `signedOut`; the check stops |
| No HTTP status | `signedOut` if `gh` asks to sign in, else `unreachable`; the check stops |
| Anything else (403, 429, 5xx, other text, time out) | `unexpected`; the check stops |

A check that stops reports the problem and discards the results already read, so it moves nothing. What `gh` printed is
never logged, shown or sent: the user sees one of our own sentences.

## Periodic check

- Beside each runner and the console: once at the start, then every 5 minutes, only while the switch is on.
- Before each check: take the lock file `pull-requests/{projectId}.lock` in the data folder without waiting, and read the time of the last check on this PC. If the lock is taken, or that time is less than 5 minutes ago, do nothing.
- It reads only PRs in `unchecked`, `open` or `draft`. With none, GitHub is not contacted.
- It never holds or stops a runner: a failure is reported once, and tried again after 5 minutes.
