# Contract: console views and keys

All shortcuts are bound at application level (R1) and inactive while a text field has focus
(palette, dialogs). `?` shows this table in the console.

> **T-41 (approved by the human, 2026-12-27)**: the project view is built around the agents. The board
> columns left it (the web board shows them), the feed is a view of its own, and Enter no longer attaches.

## Views

| View | Content |
|---|---|
| **Overview** (`o`) | one block per known project: name, state, agents with state badges; on top, the **pending questions** of all projects (project · agent · tool · one-line request · time left), one line each, cut with `…`; more than fit scroll with the selection |
| **Project** (`p` next; `1`–`9` on the overview) | left: the agents and the "For you" box; right: the selected agent's live activity (below) |
| **Agent** (`l`, or Enter when no message is marked) | the same activity over the whole width, with the last turn (outcome, time, estimated cost labelled `≈$`) and queued messages under the header; `↑`/`↓` select a line, Enter opens its full text |
| **Feed** (`f`) | the project's messages, one line each, newest last, "N more" when trimmed; `↑`/`↓` select, Enter opens the full text. Among them, in bold (010), the leads' answers to permission requests and the human's blocks: `architect approved be-dev [blocked]: <reason> · <action>`, with the outcome so far (`not run yet`, `waiting for you`, `allowed`, `denied`, `blocked`); Enter opens the whole request with every answer |
| **Palette** (`:`) | one-line input with history (↑/↓), output pane below |

### Project view

```text
┌┤shop ● online ───────────────────────────────────────────────── 21:14├┐
│ AGENTS                       │ be-dev · claude · running for 3m · T-40 │
│ 1 ● fe-dev           run     │ 21:06 ← architect: T-40 board, rec… [↵] │
│     T-39  codex              │ 21:07 $ git fetch origin main           │
│ 2 ● be-dev           ask  ⚠◀ │ 21:08 ✎ writer.js                       │
│     T-40  claude             │ 21:12 ✓ 109 passed  ✗ 1 failed          │
│ ⚠ FOR YOU (1)                │ 21:13 ⚠ permission: Bash: git grep -n…  │
│ be-dev: Bash: git grep -n…   │                                         │
│ [y] yes  [n] no · 14m left   │                                         │
│ 1-9/Tab agent · ↵ detail · m message · d directive · …                 │
└────────────────────────────────────────────────────────────────────────┘
```

- **Title**: project name, connection state (an offline project keeps its last known state on screen), clock.
- **Agents**: number (`1`–`9`, by position), state dot, name, short state, current task (the `doing` task
  assigned to it, `+n` when there are more) and CLI kind; `◀` marks the selected agent, a yellow `⚠` an agent
  with a pending permission question. When two lines per agent do not fit, one line each; when that does not
  fit either, the list scrolls with the selection.
- **State dot**: green `●` running (also starting, attached, waiting on a permission), grey `○` waiting or
  paused, red `●` failed (also runner gone, state unreadable), dim `○` stopped.
- **For you (N)**: always visible, also with 0. The project's pending permission questions, oldest first; the
  first one with its request (up to 3 lines; when it is cut the box also shows `[v] view request`: `v` opens it
  whole, whichever agent is selected). `y`/`n` answer **that one**, whichever agent is selected. The box, the
  overview rows and the activity leave out only the fixed words before the request (010: `Permission request from <agent>
  (<cli>).`, `Answer yes or no. The request, all of the last line, as the agent wrote it:`, `tool`): the reason why the
  human is asked, tool, whole input and folder stay. If those words are not exactly these, or appear twice (the agent wrote
  them too), the text is shown as it is. The dialog has the text as sent.
- **Lead approved (N)** (010): below "For you", only when there is one: the leads' approvals in their undo window, the one
  that ends first with its action, the lead's reason, the time left (`0:24`; `ending` when it is over and the server has not
  closed it yet) and `[b] block`. They do not count in "For you". On a low terminal one line is left: key, time, agent. The
  overview lists those of all projects below the questions, two lines each, the first three. `b` blocks **the first one
  shown**, at once and without a question; the server says if it is too late. For 1 s after another approval left the first
  place `b` does nothing; the second counts only while the list is on screen, not under the help, a dialog, "terminal too
  small" or on another screen. An offline project blocks nothing, and its windows go when their time is up.
- **Whom a request is with** (010): `ask` is for the human; `lead` and `undo` are not. The activity header shows
  `permission (undo 0:24)`.
- **Keys meant for something else decide nothing** (a notice says why):
  - `y`/`n` do nothing for 1 s after another question becomes the one they answer, or after its request text
    arrives: on the project screen when it takes the first place (also after none), on the overview when the
    selection moves to it because the selected one went away, and when the next screen answers another question
    than the last one seen. Not for the one already there when the console opens, nor for one selected with `↑`/`↓`,
    unless that one has itself been in the list for less than 1 s, or the selection had just moved by itself or its
    question had gone away: then the arrow was meant for the list as it was;
  - these pauses count only while the question can be read: one that came, or whose pause was running, under a
    dialog, the help or "terminal too small", on a screen without permission questions (agent, feed) or during an
    attach starts its pause when it is on screen again. The same for a confirmation
    (the help does not cover it: it is in the status line);
  - a request that is **cut** on screen, or whose row is not on screen (overview too), is not approved there: `y` opens it whole, like `v`, and
    only `y` in that dialog approves, after 1 s and once the end of the text has been on screen. `n` denies at
    once, on the screen; in the dialog it also waits 1 s. Esc or Enter closes the dialog without an answer;
  - `y` is refused while the request is not loaded (`loading request`), on the overview too; `n` is not;
  - after `s` `x` `X` `R` `m` `d` `t`, `y`/`n` answer no permission until the command has asked its own question
    or ended, whichever screen is open by then: the question and the result show on that one. When the console
    closes or hands the terminal to an attach first, the question counts as answered no;
  - a confirmation, in the palette too, ignores `y`/`n` for its first 0.5 s (`Esc` cancels at
    once). Several come one after the other.
- **Activity header**: agent · cli · state and for how long · task.
- **Activity**: oldest first, the newest lines that fit. One line each, cut with `…` to the width; line breaks
  in a message show as `⏎`.

  | Mark | Line |
  |---|---|
  | `←` | a message to the agent: sender and body |
  | `$` | a command run |
  | `✎` | a file edited or written |
  | `✓` / `✗` | tests passed / failed, from the output of a test runner run as a command (`dotnet test`, `pytest`, `npm test`, …); when the command failed without a failed count, the failure beside what passed; or a tool error |
  | `⚠` | a permission question, and its outcome |
  | none | what the agent says, other tools, runner events |

- **`[↵]`** marks the newest message or permission question on screen: Enter opens its full text in a dialog.
  With none on screen Enter opens the Agent view. A log line opens with the whole text from the log, line
  breaks included, also where `team logs` cuts it at 200 characters.

### Size

- From 100 columns: the left pane as above.
- 80 to 99 columns: the left pane shrinks to number, dot and name (with the `⚠` and `◀` marks), one line per
  agent; the "For you" box stays.
- Under 80 columns: one column, the agents and the "For you" box above the activity.
- Under 40×10: "terminal too small" notice only.

## Keys

| Key | Where | Action (same rules as) |
|---|---|---|
| `y` / `n` | overview: the selected question; project: the first of "For you" | `team answer <id> yes|no` as human; no-op with a notice if no longer pending |
| `v` | overview, project | the whole request of the question `y`/`n` would answer, in a dialog where `y`/`n` answer it; without a question, the whole request of the approval `b` would block |
| `b` | overview, project | block the lead's approval shown first (`team permission block <id>` as human; 010) |
| `1`–`9` | overview | open that **project** |
| `1`–`9` | project, agent | select that **agent** |
| `Tab` / `Shift+Tab` | project, agent | next / previous agent (wraps around) |
| `↑` / `↓` | project; agent, feed; overview | select an agent; a line; a question |
| Enter | project | full text of the message marked `[↵]`, else the agent view. **Never attaches** |
| Enter | agent, feed | full text of the selected line in a dialog |
| `l` | project | agent view |
| `r` | project, agent | raw JSON lines / readable |
| `a` | project, agent | attach (`team attach`); asks "interrupt the current turn?" when one runs (No = wait) |
| `s` | project, agent | start (`team up <agent>`; wider-permissions dialog when needed) |
| `x` / `X` | project, agent | stop / stop now (`team stop [--now] <agent>`, `X` confirms) |
| `R` | project, agent | restart (`team restart <agent>`, wider-permissions dialog when needed) |
| `m` / `d` | project, agent, feed | send message / directive (dialog: to, body) |
| `t` | project | add task (dialog: title, assignee, team) |
| `f` | project, agent, feed | open the feed; in the feed, back to the project |
| `A` | project | add agent from a profile (contracts/profiles.md); was `a` before T-41 |
| `P` | anywhere | manage custom profiles |
| `F` | overview | forget a project in `folderNotFound` state (confirms); was `f` before T-41 |
| `:` | anywhere | palette |
| `p` | anywhere | next project |
| `o` | anywhere | overview |
| `Esc` | anywhere | back / close dialog |
| `q` | anywhere | quit (confirms if an add-agent run is in progress) |
| `?` | anywhere | help |

**Number keys**: they pick what the screen numbers. On the overview that is the projects, inside a project the
agents; from a project another one is reached with `p` or `o` then its number. In the feed they do nothing.

The selected agent is kept by name: a refresh, a runner that appears or disappears, an attach or a visit to
another view does not change it. Only when that agent itself is gone does the nearest one take its place.

The footer shows the main keys in whole words, on as many lines as they need.

Every action's result or error is shown in the footer's place for 5 s and appended to the palette output
pane. Text from agents, messages, logs and permission files is passed through `ConsoleText.Safe`
(research R8), in dialogs too.
