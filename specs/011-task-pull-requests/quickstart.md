# Quickstart: checking the feature end to end

Tests use a fake `gh` on PATH and a server of their own. The last section is for the human, with the real GitHub.

## With the fake gh (tests/AgentTeam.E2E.Tests)

| # | Steps | Expected |
|---|---|---|
| 1 | Two tasks in done and review; `team task link <url> T-1 T-2`; open the board | T-1 says "waiting for merge", T-2 shows the PR without the mark; `team pr list` has the PR once with both tasks |
| 2 | The fake says merged; `team pr check` twice | Both tasks are in done and released after the first run, with PR and commit in the history. The second run adds no history and no event |
| 3 | An agent waits with a runner during step 2 | No turn starts and its inbox stays empty |
| 4 | The fake says closed, not merged | The task does not change and is listed as needing the human |
| 5 | The fake fails: signed out, no network, 404, unexpected text, never ends; then no `gh` at all | Each gives its own sentence. No task changes. After 15 minutes on the test clock the board says "not up to date" |
| 6 | The fake prints a token in its error output | The token is in no log, answer, event or database file |
| 7 | `team pr periodic on`, two runners; advance the clock by 5 minutes | The fake ran once for each open PR, not once for each runner |
| 8 | Merge while no runner runs, then start one | The task is released after the first check |
| 9 | `team task release T-1 T-2`, then `team task move T-1 todo` | Both leave the done column for Released, whose number is visible while it is closed. T-1 comes back to todo without the mark |

## Going back to the previous version (by the tester, on a copy)

1. Copy the data folder of a server that has released tasks. Never use the real one.
2. Start the previous server version on the copy: `team board` shows the released tasks as done, and tasks can be added and moved. Reopen one released task and bring it back to done.
3. Start the new version on the same copy: the marks are there, except on the task reopened in step 2.

## With GitHub (by the human)

1. `gh auth status` says that you are signed in.
2. Link a PR that you are about to merge: `team task link https://github.com/OWNER/REPO/pull/N T-n`.
3. Merge it on GitHub, then run `team pr check`. The task is released.
4. `team pr periodic on`, link and merge another one, and wait up to 10 minutes with the team running.
