# Research: Team Console

## R1 — Terminal toolkit (spike, 2026-12-15)

**Decision**: Terminal.Gui v2, pinned to **2.6.0** in `Directory.Packages.props`, referenced only by
`AgentTeam.Cli`.

**Spike** (throwaway console app, not committed): a list of three agents, a status line updated
from a background thread, `y`/`n` answers, Enter to hand the terminal to a child process, `q` to
quit; driven with `tmux send-keys` and read with `tmux capture-pane` in a 100×20 pane.

| Check | Result |
|---|---|
| Package | 2.6.0 stable, MIT, targets `net10.0`, builds and runs on `net11.0` with `TreatWarningsAsErrors` |
| First paint | ≈ 440 ms (debug build, tmux) |
| Live refresh from another thread | `app.Invoke(() => …)` from a `Task.Run` loop: status line refreshed every 500 ms while keys were handled |
| One-key answers | a `ListView`'s own `KeyDown` never sees letter keys (its type-ahead search consumes them); `app.Keyboard.KeyDown` (application level) sees `y`, `n`, `q` and arrows. **Rule: global shortcuts are bound at application level, and are disabled while a text field has focus** |
| Child process full screen | no in-place suspend usable for a child (`IDriver.Suspend` is a SIGTSTP self-suspend, Unix only). Working pattern: `RequestStop` → dispose the `IApplication` (terminal restored, input thread stopped, the child owns stdin) → run the child with inherited stdio → `Application.Create()` + `Init()` again. View state lives in a model outside the views, so the console comes back where it was. Verified: text typed in the pane reached the child, the console came back with selection and log intact |
| Single-file publish | `linux-x64` self-contained, compressed: 42.5 MB vs 40.1 MB for an empty console app (+2.3 MB); the binary runs |
| Native dependency | `Onigwrap` (through TextMateSharp) ships runtimes for all five release RIDs (linux-x64/arm64, osx-x64/arm64, win-x64); `IncludeNativeLibrariesForSelfExtract` (already set) bundles it |

**Not checked**: Windows console host / Windows Terminal, macOS Terminal.app, a resize during an
attach. They are verification tasks (quickstart Q9), not blockers: Terminal.Gui supports all three.

**Alternatives considered**:
- *Spectre.Console* (live rendering only, no input focus or widgets): the console needs focus,
  lists, dialogs and text fields.
- *Hand-made ANSI rendering*: the same work as a toolkit plus Windows input handling; no.
- *Terminal.Gui 1.x*: maintenance mode; v2 has the instance-based `IApplication` that makes the
  dispose/recreate pattern clean and testable.

## R2 — Attach from the console

**Decision**: the console reuses `AttachSession` (005) unchanged. Sequence: the model stores the
current view → the UI loop stops and the `IApplication` is disposed → `AttachSession.RunAsync`
prints its own lines (waiting for the turn, or interrupting after a yes/no asked on the plain
terminal) and runs the CLI with inherited stdio → on exit the console prints the exit code on one
line, recreates the application and restores the view.

**Rationale**: same rules as `team attach` by construction (FR-007); the interrupt confirmation is
asked inside the console *before* tearing it down (a dialog), so the plain-terminal phase only shows
progress.

**Alternatives**: embedding a terminal emulator view (pty + VT parser) — that is the herdr backend's
job (ROADMAP), out of scope.

## R3 — Known projects

**Problem**: `credentials.json` maps project ids to tokens but holds neither folder nor server; the
server's project list is unauthenticated and not a source (spec Assumptions).

**Decision**: a local registry `~/.agent-team/projects.json` (contracts/known-projects.md): one
entry per project folder the human used, `{projectId, name, folder, server, lastSeenAt}`. Written
(upsert, under a lock, owner-only, atomic rename like `credentials.json`) by `team init`, by
`team up`/`restart`, and by `team console` started inside a project folder. A project is listed only
if `credentials.json` also holds a **human** token for its id (FR-001). Projects that predate 006 are
discovered once from `runners/<projectId>/*/agent.json` (`serverUrl`) and `state.json`
(`grantedPermissions.workdir` → walk up to `.team/config.json`); `team console --add <folder>` adds
one by hand.

**Alternatives**: scanning the disk for `.team/config.json` (slow, surprising); asking the server
(unauthenticated listing, and the server does not know folders).

## R4 — Live data per project

**Decision**:
- **Runner view and permission questions**: local files (`runners/<pid>/<agent>/state.json`,
  `permission.json`, locks), read by the same code as `team runners` every 500 ms. No server
  round-trip; works when the server is down.
- **Board and feed**: `GET /projects/{pid}/board/view` (human token) for the snapshot, then
  `GET /projects/{pid}/events/stream` (SSE, existing client) from `lastEventId`; an event marks the
  project dirty and a new snapshot is fetched at most every 500 ms (coalescing keeps up with
  hundreds of messages per minute; the feed shows "N more" when the list is full).
- **Offline**: a failed connection marks the project offline (last snapshot kept, shown dimmed) and
  retries with backoff 1 s → 30 s; other projects are independent tasks.
- **Log tail**: `LogsCommand`'s private `LogTail` (`ReadNew`) and its line formatter (`Print`) move to
  a public `Runner/LogFollower.cs` that returns formatted lines instead of writing them; `team logs`
  keeps its output byte for byte (its existing tests guard it).

## R5 — Command palette

**Decision**: the palette runs `CliApp.RunAsync` **in-process** with a `CliEnvironment` built for
the console: `Out`/`Error` = buffers shown in the output pane, `CurrentDirectory` = the project
folder, variables `AGENT_TEAM_PROJECT` = project id, `AGENT_TEAM_SERVER` = its server,
`TEAM_AGENT` removed (identity `human`), `InputIsTerminal = false`. Before running, the console
splits the line with `System.CommandLine.Parsing.CommandLineParser.SplitCommandLine` (quotes, no
expansion, no globbing), rejects `--project`, `--server`, `--as` (and `=` forms) and the commands `serve`,
`run-agent`, `permit`, `console`, `attach` (FR-010). Commands that ask a confirmation (`up`,
`restart` wider permissions; `stop --now`) are detected by the console from the same checks the
commands use (`WiderPermissions`) and confirmed in a dialog first; the command then runs with
`In` = the answer and `InputIsTerminal = true`.

**Rationale**: one grammar, one behaviour (FR-020, principle II); no subprocess per command.

**Alternative**: spawning `team …` as a child process — slower, and output colours/escapes would
need stripping anyway.

## R6 — Agent profiles

**Decision**: built-in profiles are an embedded JSON resource (`Templates/profiles.json`), custom
ones in `~/.agent-team/profiles.json` (contracts/profiles.md). A profile maps 1:1 to an
`agents.json` entry plus a `startingPrompt` (not an `agents.json` field: that file rejects unknown
properties). The starting prompt is sent as a normal message from `human` once the agent's runner
has joined (state `waiting`), so it is the first turn's input — no new runner feature.

**Add-agent steps** (each one checked before the next, reported as done/not done on failure):
validate name (`Names` rules, unused in `agents.json` and in the project) and folder (absent) →
`git worktree add <folder> -b agent/<name>` from the project's current HEAD → copy local files that
are not tracked by git (`TEAM.md`, `.mcp.json`, `.team/agents.json` is **not** copied: it stays in
the project root) → write `agents.json` (temp + rename; existing content re-read and validated
first) → `team up <name>` → wait ≤ 30 s for `waiting` → send the starting prompt. A failure after
the worktree step never removes the worktree (the human's call), but `agents.json` is either
written whole or untouched.

## R7 — Web board project switcher

**Decision**: `team board --web` creates a board token for **every** known project on the same
server as the current one (the page can only call its own origin: `connect-src 'self'`) and passes
them in the URL fragment: `#token=<current>&p=<pid>.<token>,<pid>.<token>`. The page keeps the
list in `sessionStorage`, shows a switcher with the project names (from each project's
`board/view`), and switches by reloading the data with the other token. A link opened by someone
else carries only what was put in its fragment (FR-019 scenario 2). No server change.

**Alternatives**: a server endpoint listing a human's projects — the server has no cross-project
human identity (one human token per project), so it would need a new auth concept (v3).

## R8 — Escaping agent text (FR-018, SC-006)

**Decision**: every string from the server, logs or permission files goes through one
`ConsoleText.Safe(string)` before reaching a view: C0/C1 controls, DEL, bidi overrides and
zero-width characters become `\u{XXXX}`-style visible escapes; newlines become `⏎` in one-line
views. It reuses `AdapterText.OneLine`'s character classes. Terminal.Gui writes cells, not raw
strings, but escape sequences inside a cell's text would still reach some drivers: escaping is done
before, never relied on the toolkit.
