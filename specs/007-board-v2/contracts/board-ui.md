# Board UI contract (007, extends 002 board-ui.md and 006 board-switcher.md)

Stable `data-testid` attributes for Playwright tests.

## Menu (`nav`)

Items `nav-overview` (default), `nav-attention` (Needs attention), `nav-kanban`, `nav-questions` (with `nav-questions-count`, hidden
at 0), `nav-agents`, `nav-feed`; the current one has `aria-current="page"`. The 006 project
switcher stays in the header; switching project keeps the current view (agent view → Agents of the
new project when the agent does not exist there).

## Testids that differ between views

- The overview's team panel list is `team-agents` (the Agents view owns `agents`; its rows are `agent-row-{name}` with
  `agent-row-name|status|task|unread|questions|runner` inside).
- The feed section is `feed` in the overview and `feed-full` in the Feed view (same element, same filters).
- Questions list `questions-list`; agent view: `av-name`, `av-status`, `av-task`, `av-turn-rows`, `av-turn-{n}`,
  `av-log-lines`, `av-log-line`, `av-log-latest`, `av-message-rows`, `av-questions-empty`, `av-cmd-{logs|attach|restart}`,
  `av-copy-{…}`.

## Routes

`/board/{pid}` overview (today's page) · `/attention` · `/kanban` · `/questions` · `/agents` · `/agents/{name}` ·
`/feed` (all under `/board/{pid}`). Menu clicks use `pushState`; back/forward re-render; reload
lands on the same view. Unknown sub-path → overview. No token ever in the path or query.

## Needs attention (`attention`)

The current project’s permission requests and optional lead approval windows appear first,
earliest deadline first. A required answer takes precedence on a tie. Open questions to the
human follow, oldest first, then blocked tasks with their reasons. Each `attention-{id}`
opens the existing question, approval panel or task detail. The destination keeps the link’s
existing permissions.

The navigation count `nav-attention-count` excludes optional approvals and hides at zero.
The browser title uses the same count in parentheses and the tab icon shows a contrasting mark.
Both indicators and the badge clear on disconnect, loss of access, or stale question or task data.
Only a fresh list with no entries shows `attention-empty`. The `attention-stale` notice warns
when the connection drops, a snapshot fails or an update is more than two polling periods old.

## Questions view (`questions`)

Rows `question-{id}`: `q-asker`, `q-age` (relative, updated every 10 s), `q-expiry` (time left,
permission only; red under 2 min), `q-thread`, `q-text` (full text, wrapped, escaped).
- With an answer token: permission → buttons `q-yes`, `q-no`; all normal questions offer
  `q-quick-yes` and `q-quick-no` (send “yes” or “no” in one click). Typing any text disables
  both shortcuts until the draft is cleared. Only `q-input` + `q-send` submit the draft
  (Enter sends, empty refused). While sending, controls disabled. Errors in `q-error`
  (`already_answered`, `question_expired`, `unauthorized` → "answer link expired or revoked: run
  `team board --web --answer`").
- Without: a question shows `q-command` = `team answer <id> "<your answer>"` with a copy button `q-copy`; a
  permission and a normal question both show two separate commands `q-command-yes` = `team answer <id> yes` and `q-command-no` =
  `team answer <id> no`, each with its own `q-copy-yes` / `q-copy-no` (never `yes|no` in one: a POSIX
  shell would run `yes` as a pipeline and grant by accident); and a
  banner `questions-readonly` explains `team board --web --answer`.
- Empty: `questions-empty` "No open questions".
- Rows disappear on `question.closed` or after a successful answer (≤2 s, SC-002); a permission whose
  `expiresAt` has passed leaves the list and the count by itself at that moment (FR-002), without waiting
  for the poll or the server's sweep.
- A fresh link (fragment with a token) replaces what the tab kept: the answer tokens of earlier links are
  dropped; only a reload without a fragment keeps them.

## Agents view (`agents`)

Rows `agent-row-{name}`: name, role, CLI, status, current task, unacked count, open questions count,
runner state when known. Click → agent view.

## Agent view (`agent-view`)

Header: name, role, CLI, status, current task, reserved files (`av-files`).
Sections: `av-questions` (open questions of this agent, same rows and controls as Questions view),
`av-turns` (last turns: start, duration, outcome, cost), `av-log` (live log, newest at bottom,
auto-scroll unless the user scrolled up; `av-log-gap` rows for gaps; `av-log-none` "No runner log
for this agent (not started by a runner)"), `av-messages` (recent messages from/to the agent),
`av-commands` (`team logs -f <name>`, `team attach <name>`, `team restart <name>`, each with copy).
Log lines: plain text, control characters as `\uXXXX`, one line, cut at 2000 chars with `…`.

## Feed view (`feed-full`)

The 002 feed with its filters, full height.
