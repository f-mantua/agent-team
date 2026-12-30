# Research: how a merge is noticed

Input for decision 1 of [spec.md](spec.md), accepted by the human on 2026-12-30. Statements about this project were read in the code of main `0bd9a68`.
Statements about GitHub and its `gh` command come from general knowledge, were **not** checked, and are listed at the
end for confirmation.

## What the project does today

- A task reaches `done` only from `review` (`TaskService`). The move sends no message, so closing a task already wakes nobody.
- Clients read task states as a fixed list (`TeamJson`), so an older CLI or runner refuses a state it does not know, such as merged.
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
| 2. Closed (now: in merged) with PR and merge commit, only when all are merged | Yes | Yes | Yes | Yes |
| 3. Closed without merge is shown, not closed | Yes | Yes | Yes | Yes |
| 4. Catches up after the PC was off | Yes, at the next start | Yes, at the next start | Not alone | Yes, when run |
| 5. Says when it is not up to date | Yes | Yes | Hard: silence looks like "nothing new" | Yes |
| 6. No GitHub credential in server, board or logs | Yes | Only for public repositories | A shared secret, not a GitHub sign-in | Yes |

Requirements 2 and 3 do not depend on the option, because the closing rule is in the server.

## Recommendation

**d first, then a.** They are one mechanism: (a) is (d) started by a timer. The first is useful alone, and nothing is
thrown away. The server accepts facts ("this PR was merged, with this commit") and not a way of getting them, so (b) for
public repositories or (c) can be added later without touching the closing rule.

## To confirm before planning

1. `gh` can give, for a PR address, its state, whether it is a draft, and the merge commit and time, in a machine-readable form.
2. `gh` is signed in for the user that runs `team up`, and the runners find it (on WSL it may be installed only on Windows).
3. How `gh` reports "not signed in", "no network" and "no such PR", so that the three can be told apart.
4. The request limit for a signed-in user. One request per open PR every 5 minutes is 12 an hour for each open PR.
5. Whether the repository will stay public: this decides if (b) is ever an alternative.
