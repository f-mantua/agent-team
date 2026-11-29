# Board UI contract (002)

What the page shows and how it behaves; browser tests (research R9) assert this contract through
the stable `data-testid` attributes listed here.

## Layout

```
┌ header: project name · connection state (data-testid=conn: live | reconnecting | unauthorized) ┐
├ filters: team, assignee, "hide done"                                                         ┤
├──────────── kanban (data-testid=column-{status}) ────────────┬──── team panel ───────────────┤
│ todo │ doing │ review │ blocked │ done                        │ agent rows (agent-{name})     │
│ cards: data-testid=card-{T-n}                                 │                               │
├──────────────────────────── feed (data-testid=feed) ─────────┴───────────────────────────────┤
│ filters: agent, thread, type · rows data-testid=msg-{id} · "load older" (feed-more)          │
└──────────────────────────────────────────────────────────────────────────────────────────────┘
task detail: side drawer data-testid=task-detail, opened by clicking a card
```

## Header and filters

Project name (`project-name`), connection state (`conn`, text and `data-state`: live | reconnecting |
unauthorized) and, when there is something to say, a banner (`conn-message`). Kanban filters in
`filters`: `filter-team`, `filter-assignee` ("Everyone", "Unassigned", names), `filter-hide-done`.
Containers: `board`, `kanban`, `team`, `feed`, `task-detail`.

## Column (`column-{status}`)

Status name and number of tasks (`column-count`, after the filters); with "hide done" the done column
collapses and says how many tasks are hidden.

## Card (`card-{T-n}`)

Number (`card-number`), title (`card-title`), assignee or "unassigned" (`card-assignee`), time in
status (`card-age`, e.g. `40m`, `3h`, `2d`), blocked reason (`card-blocked`, only when blocked), open
dependencies (`card-deps`, e.g. "waits on T-2"), team when not `default`, comment count
(`card-comments`, `💬 n`, only when > 0; BoardTaskDto.commentCount, kept up to date by the board-view
refresh that follows `task.commented`). Clicking a card (or Enter / Space on it) opens the task detail.

## Agent row (`agent-{name}`, in the list `agents`)

Name (`agent-name`), team, role, CLI kind, status badge (`agent-status`: idle | busy | waiting |
offline), current tasks (`agent-tasks`), reservations (`agent-reservations`, patterns), unread count
(`agent-unread`). Row gets class `attention` and an explanation (`agent-attention`: "offline" |
"unread messages, not waiting") when `needsAttention`.

## Feed row (`msg-{id}`)

Time (`feed-time`), sender (`feed-from`) → recipients (`feed-to`), type badge (`feed-type`;
directive, bug, comment visually distinct), thread (`feed-thread`), priority when not normal
(`feed-priority`), text (`feed-body`: plain text, line breaks kept, long text collapsed with "more",
`feed-expand`). Filters: `feed-filter-agent`, `feed-filter-thread`, `feed-filter-type`; older
messages with `feed-more`.

## Task detail (`task-detail`)

Title (`detail-title`), status (`detail-status`), description (`detail-description`), assignee
(`detail-assignee`), team (`detail-team`), dependencies (`detail-deps`), a close button
(`detail-close`), history list (`task-history` of `history-entry`: `history-status`, `history-by`,
`history-at`, `history-reason`), related messages (`task-messages`, from `GET messages?task=`),
comments (`task-comments` of `comment`: `comment-author`, `comment-body`) and a form
(`comment-input`, `comment-send`) to add a comment as human. Errors from the server are shown inline
(`comment-error`).

Decision: related messages exclude `comment` messages — every comment already appears, once, in the
comments list (its message is in thread `task-<T-n>`, which `GET messages?task=` matches).

## Behaviour

- Initial load: `GET board/view` + `GET messages?limit=50`, then stream from
  `view.lastEventId`.
- Events applied: `task.created|updated` (re-fetch that task), `task.commented`,
  `message.sent` (feed + unread counters), `message.acked` (unread counters),
  `agent.joined|left`, `reservation.*`; any of these also schedules a throttled board-view refresh.
  Plus a board-view refresh every 5 s.
- Disconnect: `conn = reconnecting`, retry 1 s, 2 s, 5 s, 10 s…; on reconnect resume from the last
  event id; no duplicate feed rows (dedup by message id).
- `401`/`403` from any call: `conn = unauthorized` with the text "This board link is not valid any
  more. Run `team board --web` in the project folder to get a new one."
- All data rendered with `textContent`; no inline scripts or styles (CSP).
