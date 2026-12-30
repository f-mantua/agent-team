# Research: how a merge is noticed

Input for decision 1 of [spec.md](spec.md), accepted by the human on 2026-12-30. Statements about this project were read in the code of main `0bd9a68`.
What was checked about GitHub's `gh` command is at the end; the rest about GitHub is general knowledge.

## What the project does today

- A task reaches `done` only from `review` (`TaskService`). The move sends no message, so closing a task already wakes nobody.
- Clients read task states as a fixed list (`TeamJson`), so an older CLI or runner refuses a state it does not know. They ignore a field they do not know.
- An older server also fails on an unknown task state (`SqliteValues.ParseEnum`), but ignores unknown columns, tables and migrations.
- References, `pr:` included, are set only when a task is created, and the board does not know the state of a PR.
- The server usually runs in a container, which has neither the user's GitHub sign-in nor the `gh` command.
- The runners and the console run on the user's PC as the user. A runner is plain code between model turns, so what it does there costs no tokens.
- The constitution (principle V) wants every external integration optional and not needed for basic operation.

## The options

### a. Periodic check on the user's PC

The CLI, inside a runner or the console, asks GitHub through the user's signed-in `gh` and reports the facts to the
server. The server applies the closing rule.

- **For**: no new credential and nothing to configure on GitHub; private repositories work; the server needs no internet access; catches up at the next start.
- **Against**: works only while a runner or the console runs on that PC. Several runners must agree on who checks.
- **If it fails**: the state gets old, and the board says so.

### b. The server asks GitHub

- **For**: works while no agent runs; one place that checks.
- **Against**: a private repository needs a token in the server, against requirement 6 of T-88. The server gets outgoing internet access that it does not need today. Without a token, only public repositories work, with a low request limit.
- **Note**: for a public repository it needs no credential. It is then the only real alternative to (a), and could be added later.

### c. GitHub calls the server (webhook)

- **For**: seconds instead of minutes, and no polling.
- **Against**: the server must be reachable from the internet, while today it listens on the machine or the local network. It needs a shared secret and a setting on GitHub. Calls made while the PC is off are not simply caught up, so a check like (a) or (d) is needed anyway.

### d. A command that checks all linked PRs

- **For**: the smallest useful step; same credential position as (a); works with no runner; easy to test.
- **Against**: somebody must remember to run it, which is part of the problem T-88 describes.

## Against the requirements of T-88, part 2

| Requirement | a | b | c | d |
|---|---|---|---|---|
| 1. Plain code, no model turn, no message that wakes an agent | Yes | Yes | Yes | Yes, when the human runs it; an agent that runs it is already in a turn |
| 2. Closed (now: released) with PR and merge commit, only when all are merged | Yes | Yes | Yes | Yes |
| 3. Closed without merge is shown, not closed | Yes | Yes | Yes | Yes |
| 4. Catches up after the PC was off | Yes, at the next start | Yes, at the next start | Not alone | Yes, when run |
| 5. Says when it is not up to date | Yes | Yes | Hard: silence looks like "nothing new" | Yes |
| 6. No GitHub credential in server, board or logs | Yes | Only for public repositories | A shared secret, not a GitHub sign-in | Yes |

Requirements 2 and 3 do not depend on the option, because the closing rule is in the server.

## Recommendation

**d first, then a.** They are one mechanism: (a) is (d) started by a timer. The first is useful alone, and nothing is
thrown away. The server accepts facts ("this PR was merged, with this commit") and not a way of getting them, so (b) for
public repositories or (c) can be added later without touching the closing rule.

## Facts about gh

Checked by the architect on 2026-12-30, on the human's PC, with gh 2.106.0 in WSL.

1. The REST call for one PR (`gh api repos/OWNER/REPO/pulls/N`) gives its state (open or closed), whether it is a draft, whether it was merged, and the merge time and commit. Use it rather than `gh pr view`, whose GraphQL calls may be blocked in some environments.
2. gh is installed and signed in for the user that runs `team up`. A PC without gh must still be handled.
3. Every failure ends with exit code 1. The HTTP status tells them apart (`gh api -i` prints it): 404 is no such PR or no access, 401 is not signed in, and no status at all is no connection.
4. A signed-in user has 5000 requests an hour. One open PR checked every 5 minutes uses 12.
5. The repository is public today, but this must not be taken for granted.

### Recorded answers of gh api -i

Recorded by the architect on 2026-12-30 with `gh api -i repos/f-mantua/agent-team/pulls/N`. Only the fields used are listed.

| Case | First line | state | draft | merged | merged_at | merge_commit_sha | Exit code |
|---|---|---|---|---|---|---|---|
| Open (57) | HTTP/2.0 200 OK | open | false | false | null | 4e0eaa087f5227eda50c73ed9d787325866064b8 | 0 |
| Merged (55) | HTTP/2.0 200 OK | closed | false | true | 2026-12-30T13:39:17Z | 51fc89d6cff5b8031c83bb65f766a2aec27c7a4b | 0 |
| Closed without merge (31) | HTTP/2.0 200 OK | closed | false | false | null | 48797d7ba7cd5a58ead56cfce8b34b2c0cb99fe2 | 0 |
| No such PR (99999) | HTTP/2.0 404 Not Found | - | - | - | - | - | 1 |
| Not signed in (invalid token) | HTTP/2.0 401 Unauthorized | - | - | - | - | - | 1 |

- Open and closed PRs have a commit too: **only `merged` decides**, never the commit.
- Not recorded: a draft (`draft` is true, `state` stays open), and no connection (an error with no status line, exit code 1).
- The 401 comes from a wrong token. With no sign-in at all, `gh` may stop earlier and print no status line.

## Design choices for the plan

### Who applies the closing rule

- **Decision**: the server, in one write, on facts reported by the CLI.
- **Rationale**: two checks at once cannot both record a merge, and another way of noticing a merge can report the same facts.
- **Rejected**: the CLI releases the tasks with the existing command. Two runners would race, and every client would need the rule.

### What comes after done

- **Decision** (human): a mark, Released, on the task in done.
- **Rationale**: older clients and older servers ignore it, so nothing is translated or refused, and going back to an older server needs no backup.
- **Rejected**: a new state `merged`, planned first. Older clients would need a translation, and an older server could not read the database any more.

### When a mark counts

- **Decision**: while the task is in done and its state has not changed after the mark was set.
- **Rationale**: an older server reopens a task without clearing a column it does not know. Without this rule the old mark would come back when the task is done again.
- **Rejected**: deleting outdated marks at start, a second place with the same rule.

### How runners on one PC avoid double checks

- **Decision**: a lock file and the time of the last check in the data folder of the PC.
- **Rationale**: the rule is "once per PC", and each PC may or may not have `gh`. It follows the runner's own lock files.
- **Rejected**: a turn given by the server for the whole project. A PC without `gh` could take it and leave the others out.

### Where the commands live

- **Decision**: linking is `team task link`; reading GitHub is `team pr check`.
- **Rationale**: agents already run `team task` without asking, and linking is something agents do. Using the human's sign-in stays outside that rule.

### What a link is in the existing model

- **Decision**: new tables. The `refs` and `externalUrl` of a task stay as they are.
- **Rationale**: a PR belongs to several tasks and has a state of its own; a reference is a text inside one task.
