# Quickstart / validation: Web Board (002)

Runnable checks that prove the feature end to end. Details: [contracts](contracts/),
[data model](data-model.md).

## Prerequisites

- .NET 11 SDK, the repo built; CLI installed (`./scripts/install-cli.sh`).
- For browser tests only: Chromium for Playwright (`./scripts/check.sh --browser` installs it once).

## Automated

```bash
./scripts/check.sh            # all tests; browser tests reported as skipped if Chromium is missing
./scripts/check.sh --browser  # installs Chromium if needed and runs the browser tests too
```

## Manual walk-through (≈ 5 minutes)

1. Terminal A: `team serve`.
2. Terminal B, in an empty folder:
   ```bash
   git init && team init --name demo
   team join dev-1 --role dev --cli claude
   team join tester --role tester --cli copilot
   team team lead default dev-1     # or keep the human as only lead
   team task add "Login page" --assign dev-1
   team task add "Login tests" --depends T-1
   team board --web
   ```
   Expected: the browser opens on the board within 5 s (SC-001), T-1 in todo assigned to dev-1,
   T-2 in todo showing "waits on T-1"; team panel lists dev-1 and tester.
3. `team --as dev-1 task claim T-1` → within 3 s T-1 moves to doing, dev-1 shows "busy · T-1".
4. `team --as tester wait --timeout 600 &` → tester shows "waiting".
5. `team send dev-1 "hello" ; team send dev-1 "again"` → dev-1 shows 2 unread and the attention
   highlight ("unread messages, not waiting"); the feed shows both messages.
6. Open T-1, write the comment "Please also cover the empty ISBN case", send → dev-1's unread goes
   to 3; `team --as dev-1 inbox` shows a `comment` message in thread `task-T-1`;
   `team --as dev-1 task comment T-1 "Done"` → the reply appears in the detail (and the human
   receives it).
7. `team --as dev-1 task move T-1 blocked --reason "API missing"` → card in blocked with the reason.
8. Stop `team serve` (Ctrl+C): the header shows "reconnecting"; restart it: within 10 s the board
   is live again with nothing missing (SC-006).
9. `team send dev-1 "<img src=x onerror=alert(1)>"` → the feed shows the text literally, no alert
   (SC-008).
10. `team board --web --revoke` → the open page shows "not valid any more" on its next call.
