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

## Card (`card-{T-n}`)

Number, title, assignee (or "unassigned"), time in status (`card-age`, e.g. `40m`, `3h`, `2d`),
blocked reason (`card-blocked`, only when blocked), open dependencies (`card-deps`, e.g.
"waits on T-2"), comment count when > 0.

## Agent row (`agent-{name}`)

Name, team, role, CLI kind, status badge (`agent-status`: idle | busy | waiting | offline), current
tasks, reservations (patterns), unread count (`agent-unread`). Row gets class `attention` and an
explanation (`agent-attention`: "offline" | "unread messages, not waiting") when
`needsAttention`.

## Feed row (`msg-{id}`)

Time, sender → recipients, type badge (directive, bug, comment visually distinct), thread,
priority when not normal, text (plain text, line breaks kept, long text collapsed with "more").

## Task detail (`task-detail`)

Description, assignee, dependencies, history list (`task-history`: status, by, at, reason),
related messages (`task-messages`), comments (`task-comments`) and a form
(`comment-input`, `comment-send`) to add a comment as human. Errors from the server are shown inline
(`comment-error`).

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
