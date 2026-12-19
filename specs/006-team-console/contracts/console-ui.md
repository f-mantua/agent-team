# Contract: console views and keys

All shortcuts are bound at application level (R1) and inactive while a text field has focus
(palette, dialogs). `?` shows this table in the console.

## Views

| View | Content |
|---|---|
| **Overview** (`o`) | one block per known project: name, state, agents with state badges; on top, the **pending questions** of all projects (project · agent · tool · one-line request · time left) |
| **Project** (`p` picks, `1`–`9` jump) | left: agents (state, last turn outcome and time, estimated cost labelled `≈$`, queued); centre: board columns todo · doing · review · done · blocked; bottom: live feed (newest last, "N more" when trimmed) |
| **Agent** (Enter on an agent in a list without a session → explanation; `l` opens) | live readable log as `team logs -f`; `r` toggles raw JSON lines |
| **Palette** (`:`) | one-line input with history (↑/↓), output pane below |

Terminal smaller than 80×20: single column (overview and project view stack their panes); smaller
than 40×10: "terminal too small" notice only.

## Keys

| Key | Where | Action (same rules as) |
|---|---|---|
| `y` / `n` | a selected pending question | `team answer <id> yes|no` as human; no-op with a notice if no longer pending |
| Enter | agent | attach (`team attach`); asks "interrupt the current turn?" when one runs (No = wait) |
| `l` | agent | agent view (log) |
| `s` | agent | start (`team up <agent>`; wider-permissions dialog when needed) |
| `x` / `X` | agent | stop / stop now (`team stop [--now] <agent>`, `X` confirms) |
| `R` | agent | restart (`team restart <agent>`, wider-permissions dialog when needed) |
| `m` / `d` | agent or project | send message / directive (dialog: to, body) |
| `t` | project | add task (dialog: title, assignee, team) |
| `a` | project | add agent from a profile (contracts/profiles.md) |
| `P` | anywhere | manage custom profiles |
| `f` | overview | forget a project in `folderNotFound` state |
| `:` | anywhere | palette |
| `Esc` | anywhere | back / close dialog |
| `q` | anywhere | quit (confirms if an add-agent run is in progress) |
| `?` | anywhere | help |

Every action's result or error is shown in a status line for 5 s and appended to the palette output
pane. Text from agents, messages, logs and permission files is passed through `ConsoleText.Safe`
(research R8).
