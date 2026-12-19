---

description: "Task list for 006 Team Console"
---

# Tasks: Team Console

**Input**: Design documents from `/specs/006-team-console/`

**Prerequisites**: plan.md, spec.md, research.md (R1–R8), data-model.md, contracts/ (cli, console-ui,
known-projects, profiles, board-switcher), quickstart.md (Q1–Q12)

**Tests**: required. Constitution IV (TDD, non-negotiable): every implementation task is preceded by
a test task that fails first. View logic lives in `ConsoleModel` and is tested without a terminal;
views are tested headless (Terminal.Gui `IInputInjector` + `VirtualTimeProvider`).

**Organization**: by user story (spec.md). Paths are repository-relative.

**Read side from T-17**: board task T-17 (R-01, fe-dev) extracts `RunnerStatusReader` (record with
`DisplayState`: stopped, runner gone, waiting, running, permission, attached, paused, failed),
`RunnerLog` (tail with rotation, turn slicing) and `RunnerEventText` out of `RunnerCommands`/
`LogsCommand`, and moves the read side to a new project `src/AgentTeam.Runner`. 006 builds on those
types: where plan.md/research R4 say `LogFollower`, use T-17's `RunnerLog` + `RunnerEventText`
(no second extraction). Phase 3+ tasks that read runner files start after T-17 is merged in `main`
and this branch is rebased (T003). If T-17 moves files, adjust the `src/AgentTeam.Cli/Runner/...`
paths below to `src/AgentTeam.Runner/...`.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: can run in parallel (different files, no dependency on an incomplete task)
- **[Story]**: US1–US5 (spec.md)

---

## Phase 1: Setup

**Purpose**: dependency, folders, headless test harness

- [x] T001 Add `Terminal.Gui` 2.6.0 to `Directory.Packages.props` and reference it from `src/AgentTeam.Cli/AgentTeam.Cli.csproj` only (research R1); build with `TreatWarningsAsErrors` green
- [x] T002 [P] Headless harness in `tests/AgentTeam.Cli.Tests/Console/ConsoleHarness.cs`: `Application.Create(new VirtualTimeProvider())`, fake driver of a given size, `IInputInjector` key helpers, screen text capture; a smoke test that a `Window` with a `Label` renders "hello" and `q` ends the run loop (confirms the exact Terminal.Gui.Testing setup named in quickstart)
- [ ] T003 Rebase `feat/006-team-console` on `main` after T-17 (R-01) is merged; record in plan.md "Order of work" which T-17 types replace `LogFollower` (see note above)
- [x] T004 [P] Distribution check in `tests/AgentTeam.Distribution.Tests/`: single-file `linux-x64` publish still runs `team --version` and grows ≤ 5 MB over the last release size (plan Constraints); record the measured size in the test message

---

## Phase 2: Foundational (blocking for all stories)

**Purpose**: atomic local files, known projects, escaping, model skeleton, command guards

**⚠️ No user story work before this phase is complete**

### Tests first

- [x] T005 [P] Tests for `AtomicJsonFile` in `tests/AgentTeam.Cli.Tests/Config/AtomicJsonFileTests.cs`: exclusive lock file with 10 s timeout, read-modify-write, unique owner-only temp file, atomic rename, `600` file / `700` folder on Unix, concurrent writers from two processes never lose an update, unparsable file renamed `<name>.bad-<UTC>` and read as empty with a warning
- [x] T006 [P] Tests for `KnownProjects` in `tests/AgentTeam.Cli.Tests/Config/KnownProjectsTests.cs` per contracts/known-projects.md and data-model.md `Known project` (`projectId`, `name`, `folder`, `server`, `lastSeenAt`): upsert by `projectId` (later folder wins, `folder` via `RealPath`, `AGENT_TEAM_SERVER` never written), `Forget` leaves credentials untouched, `List` filtered by a `human` token in `credentials.json`, unknown properties ignored, discovery from `runners/<pid>/<agent>/agent.json` (`serverUrl`) + `state.json` (`grantedPermissions.workdir`) walking up to a matching `.team/config.json`, nothing found → empty + hint text
- [x] T007 [P] Tests for `ConsoleText.Safe` in `tests/AgentTeam.Cli.Tests/Console/ConsoleTextTests.cs` (research R8, FR-018, SC-006): C0/C1, DEL, ESC sequences (`\e]0;pwned\a`, `\e[31m`), bidi overrides (U+202E), zero-width (U+200B) become visible escapes; newline → `⏎` in one-line mode; plain text and non-Latin letters unchanged; same character classes as `AdapterText.OneLine`
- [x] T008 [P] Tests for the `team console` guards in `tests/AgentTeam.Cli.Tests/Console/ConsoleCommandTests.cs` (contracts/cli.md): inside an agent session → exit 2, same message as `team up` (FR-016); stdin or stdout not a terminal → `validation_error` "team console needs a terminal"; `--json`, `--as`, `--project`, `--server` → `validation_error`; `--add <folder>` registers the project and prints `Added project <name> (<folder>).`, no human token → `unauthorized`
- [x] T009 [P] Tests that `team init`, `team up` and `team restart` upsert the project in `projects.json` in `tests/AgentTeam.Cli.Tests/Commands/KnownProjectsUpsertTests.cs` (upsert happens before runners start; a failing upsert is a warning line, never a failed command)

### Implementation

- [x] T010 Extract `AtomicJsonFile` from `CredentialStore` into `src/AgentTeam.Cli/Config/AtomicJsonFile.cs`; `src/AgentTeam.Cli/Config/CredentialStore.cs` uses it with unchanged behaviour (its existing tests stay green) (T005)
- [x] T011 `KnownProjects` (`Upsert`, `Forget`, `List`, `Discover`) in `src/AgentTeam.Cli/Config/KnownProjects.cs` on top of `AtomicJsonFile` (T006, T010)
- [x] T012 [P] `ConsoleText.Safe` / `SafeOneLine` in `src/AgentTeam.Cli/Console/ConsoleText.cs`, sharing the character classes of `src/AgentTeam.Cli/Runner/Adapters/AdapterText.cs` (T007)
- [x] T013 Upsert calls in `src/AgentTeam.Cli/Commands/InitCommand.cs` and `src/AgentTeam.Cli/Commands/RunnerCommands.cs` (`up`, `restart`) (T009, T011)
- [x] T014 `ConsoleModel` skeleton in `src/AgentTeam.Cli/Console/Model/ConsoleModel.cs` per data-model.md `Console model`: projects map, questions, `view` (Overview | Project(pid, pane) | Agent(pid, agent, raw)), selection by key never by index, palette history ≤ 100 in memory only; unit tests in `tests/AgentTeam.Cli.Tests/Console/ConsoleModelTests.cs` first (selection survives list changes, a removed key falls back to the nearest item)
- [x] T015 `team console` command in `src/AgentTeam.Cli/Console/ConsoleCommand.cs` registered in `src/AgentTeam.Cli/CliApp.cs`: guards (reuse `RefuseInsideAgentSession`), `--add`, upsert when started in a project folder; `ConsoleHost` in `src/AgentTeam.Cli/Console/ConsoleHost.cs` with the create → run → dispose loop (R1) and terminal restored before any unhandled error is printed (T008, T011, T014)

**Checkpoint**: `team console` opens an empty overview and quits with `q`; known projects are recorded by `init`/`up`/`restart`.

---

## Phase 3: User Story 1 — See every team at a glance and answer permission questions (P1) 🎯 MVP

**Goal**: all-projects overview with agent states and pending permission questions answered with `y`/`n`.

**Independent Test**: two projects, each with a runner waiting on a permission question; open the console: both questions listed with project and agent; `y` on one lets that agent's action run, the other stays waiting (quickstart Q1–Q4).

### Tests first

- [x] T016 [P] [US1] Tests for `RunnerWatcher` in `tests/AgentTeam.Cli.Tests/Console/RunnerWatcherTests.cs` per data-model.md `Runner view` (`state`, `since`, `lastTurn`, `queued`, `hasSession`, `permission`) using T-17's `RunnerStatusReader` on temp runner folders: states equal to `team runners` (including `stopped (runner gone)`), agents in `agents.json` without a runner folder → `stopped`, poll every 500 ms with an injected `TimeProvider`
- [x] T017 [P] [US1] Tests for pending questions in `tests/AgentTeam.Cli.Tests/Console/PendingQuestionsTests.cs` per data-model.md `Pending permission question` (`questionId`, `tool`, `since`, `expiresAt` = `since` + the agent's `permissionTimeoutMinutes`, `request`): ordered by `since` across projects; `request` fetched once per id with the human token (fake `TeamApiClient`) and passed through `ConsoleText.Safe`; server offline → no `request`, answer keys disabled; ids in `permission.json` `expired` and ids no longer named disappear within one poll (US1 sc. 3)
- [x] T018 [P] [US1] Tests for the answer action in `tests/AgentTeam.Cli.Tests/Console/AnswerActionTests.cs`: `y`/`n` send `answer <id> yes|no` as `human` through the same code as `team answer`; `permission.json` re-read right before sending and a question no longer pending is a no-op with the notice "no longer pending" (FR-005)
- [x] T019 [P] [US1] Headless view test in `tests/AgentTeam.Cli.Tests/Console/OverviewViewTests.cs` (harness T002): one block per project with agents and state badges, questions on top (project · agent · tool · request · time left), `y` on the selected question calls the answer action, arrows move the selection, keys are application-level (R1) and inactive while a text field has focus
- [x] T020 [US1] (As built: the runners are simulated — the test writes `state.json`/`permission.json` and holds `runner.lock`, with real question messages on a real server — instead of FakeCli runners asking a permission; the 1 s / 2 s goals are bounded at 10 s in the test and checked by hand in quickstart Q1, T-20's rule.) E2E in `tests/AgentTeam.E2E.Tests/ConsoleOverviewTests.cs` (TestServer, fake CLI with `FAKE_CLI_SCRIPT` asking a permission, tmux; skipped where tmux is missing): two projects listed within 2 s; `y` answers one question, the other agent stays waiting; `TEAM_AGENT=dev-1 team console` → exit 2 (quickstart Q1, Q2, Q4)

### Implementation

- [x] T021 [US1] `RunnerWatcher` in `src/AgentTeam.Cli/Console/Model/RunnerWatcher.cs`: per project, `RunnerStatusReader` over `runners/<pid>/*` + `agents.json` every 500 ms → `RunnerView[]` and `PendingQuestion[]` into `ConsoleModel` (T016, T017)
- [x] T022 [US1] Question request cache in `src/AgentTeam.Cli/Console/Model/QuestionRequests.cs`: `GET /projects/{pid}/messages/{questionId}` with the human token via `TeamApiClient`, cached by id, escaped (T017)
- [x] T023 [US1] Answer action in `src/AgentTeam.Cli/Console/Actions.cs` (reuse the `team answer` command code, no copy) (T018)
- [x] T024 [US1] `OverviewView` in `src/AgentTeam.Cli/Console/Views/OverviewView.cs` bound to `ConsoleModel`; status line for results/errors (5 s); `?` minimal help listing the keys available so far; refresh via `app.Invoke` from the watcher (T019, T021–T023)
- [x] T025 [US1] Wire watcher start/stop and the overview into `ConsoleHost`; first paint ≤ 1 s with 3 projects (measured in T020) (T024)

**Checkpoint**: MVP — the human sees every team and answers permission questions with one key.

---

## Phase 4: User Story 2 — Follow one project and one agent closely (P1)

**Goal**: project view (agents, board, feed live), agent view (live log), attach full screen and back.

**Independent Test**: one project with a running agent: agent detail log grows during the turn; Enter attaches (runner `attached`), quitting the CLI returns to the same agent and the runner resumes (quickstart Q5, Q6).

### Tests first

- [x] T026 [P] [US2] Tests for `ProjectFeed` in `tests/AgentTeam.Cli.Tests/Console/ProjectFeedTests.cs` per data-model.md `Project connection` transitions: snapshot from `board/view` then SSE from `lastEventId`; events coalesced into ≤ 1 snapshot per 500 ms; feed capped at 200 with "N more"; stream failure → `offline` keeping the last snapshot, backoff 1, 2, 4 … 30 s (`FakeTimeProvider`); folder check every 10 s → `folderNotFound`; folder config with another project id → `mismatch`, never followed
- [x] T027 [P] [US2] Tests for the log pane in `tests/AgentTeam.Cli.Tests/Console/AgentLogTests.cs`: T-17's `RunnerLog` + `RunnerEventText` produce the same lines as `team logs -f` (compare with `LogsCommand` output on the same file), rotation handled, new lines visible within 1 s, raw mode shows JSON lines escaped
- [x] T028 [P] [US2] (As built: a fake `IConsoleAttacher`; the interrupt question is a y/n prompt in the status line, Esc cancels, not a dialog window.) Tests for the attach hand-off in `tests/AgentTeam.Cli.Tests/Console/ConsoleAttachTests.cs` with a fake `AttachSession` runner: model view and selection saved, application disposed before the child runs, recreated after, exit code shown on return; no session → the `team attach` explanation text, no dispose; turn running → interrupt question asked in a dialog before teardown (No = wait) (R2)
- [x] T029 [P] [US2] (As built: the agent view tests are in `ProjectViewTests.cs`.) Headless view tests in `tests/AgentTeam.Cli.Tests/Console/ProjectViewTests.cs` and `AgentViewTests.cs`: agents pane (state, last turn outcome and time, cost labelled `≈$`, queued), board columns todo · doing · review · done · blocked, feed newest last; `p`/`1`–`9` switch project, `l` opens the agent view, `r` toggles raw, `Esc` goes back, `o` overview
- [x] T030 [US2] (As built: a real runner from `team up` with the FakeCli; the FakeCli reads one typed line when FAKE_CLI_ATTACH_INPUT=1.) E2E in `tests/AgentTeam.E2E.Tests/ConsoleAttachTests.cs` (tmux, fake CLI; skipped where tmux is missing): Enter on an agent → the fake CLI owns the terminal (typed text reaches it), runner `attached` then `waiting`, console back on the same agent with the exit code (quickstart Q6)

### Implementation

- [x] T031 [US2] (As built: board view, then the newest 200 messages from GET messages, then SSE from the board's `lastEventId`; no human token = offline with that reason.) `ProjectFeed` in `src/AgentTeam.Cli/Console/Model/ProjectFeed.cs`, one independent task per project, using the existing `TeamApiClient` SSE client (T026)
- [x] T032 [P] [US2] Agent log follower adapter in `src/AgentTeam.Cli/Console/Model/AgentLog.cs` over T-17's `RunnerLog`/`RunnerEventText` (no copy of the formatter) (T027)
- [x] T033 [US2] `ProjectView` in `src/AgentTeam.Cli/Console/Views/ProjectView.cs` and `AgentView` in `src/AgentTeam.Cli/Console/Views/AgentView.cs` (T029, T031, T032)
- [x] T034 [US2] (As built: `team attach` runs in-process through `CliApp.RunAsync` in the project folder, so its refusals and exit code are the same; the prompt replaces the dialog as in T028.) Attach hand-off in `src/AgentTeam.Cli/Console/ConsoleHost.cs`: interrupt dialog → stop loop → dispose → `AttachSession.RunAsync` unchanged → print exit code → recreate → restore view (T028)
- [x] T035 [US2] (As built: a text label "offline (last known state): reason" instead of dimmed colours, so it reads the same without colour.) Offline display (dimmed last state, state label) in overview and project view (T031)

**Checkpoint**: US1 + US2 work independently; the console replaces `team runners`, `team logs -f`, `team board` and `team attach` for watching.

---

## Phase 5: User Story 3 — Act on the team without leaving the console (P2)

**Goal**: shortcuts for start/stop/stop now/restart/message/directive/task, a palette with the `team` grammar, full help.

**Independent Test**: `:` `task add "Login form" --assign dev-1` → task in todo for dev-1 and its turn starts; `x` on an agent stops it after its turn (quickstart Q7).

### Tests first

- [x] T036 [P] [US3] Tests for `Palette` rules in `tests/AgentTeam.Cli.Tests/Console/PaletteTests.cs` (contracts/cli.md "Palette rules", FR-009, FR-010): `SplitCommandLine` tokenising; `--project`, `--server`, `--as` and `--x=value` forms rejected with their hint; `serve`, `run-agent`, `permit`, `console`, `attach` rejected with their hint; empty line / unbalanced quotes → parser error text; accepted commands run in-process via `CliApp.RunAsync` with `AGENT_TEAM_PROJECT`, `AGENT_TEAM_SERVER`, `CurrentDirectory` = project folder, `TEAM_AGENT` removed, output captured; history ≤ 100, ↑/↓ navigation
- [x] T037 [P] [US3] Tests for confirmations in `tests/AgentTeam.Cli.Tests/Console/ConfirmationTests.cs`: `up`/`restart` needing wider permissions (same `WiderPermissions` check as the commands) and `stop --now` ask a dialog first; Yes → command runs with `In` = answer and `InputIsTerminal = true`; No → nothing runs (FR-011, R5)
- [x] T038 [P] [US3] Tests for shortcut actions in `tests/AgentTeam.Cli.Tests/Console/AgentActionsTests.cs`: `s`, `x`, `X` (confirms), `R`, `m`, `d`, `t` map to the same command code as `team up|stop [--now]|restart|send|directive|task add` with the selected agent/project; result/error in the status line for 5 s and in the palette output pane
- [x] T039 [P] [US3] Headless tests in `tests/AgentTeam.Cli.Tests/Console/PaletteViewTests.cs` and `DialogTests.cs`: `:` opens the palette, shortcuts inactive while typing, message/directive/task dialogs validate required fields, `?` lists every key of contracts/console-ui.md
- [x] T040 [US3] E2E in `tests/AgentTeam.E2E.Tests/ConsolePaletteTests.cs` (palette driven through the model, no tmux needed): `task add "Login form" --assign dev-1` creates the task and dev-1's turn starts; `up --as dev-1` and `serve` rejected (quickstart Q7)

### Implementation

- [x] T041 [US3] `Palette` in `src/AgentTeam.Cli/Console/Palette.cs` (T036)
- [x] T042 [US3] Agent and project actions in `src/AgentTeam.Cli/Console/Actions.cs` reusing `RunnerCommands`, message and task command code (T037, T038)
- [x] T043 [US3] `PaletteView` in `src/AgentTeam.Cli/Console/Views/PaletteView.cs`, dialogs in `src/AgentTeam.Cli/Console/Views/Dialogs/` (message, directive, task, confirm), full `HelpView` in `src/AgentTeam.Cli/Console/Views/HelpView.cs` (T039, T041, T042)

As built (US3): the palette is a modal `Dialog` (`Dialogs/PaletteDialog.cs`, not a `Views/PaletteView.cs` screen), `FormDialog` serves message, directive and task forms (a second form per kind was not needed), y/n confirmations stay in the status line (architect's decision (a)); the palette's confirmation is asked inside the palette dialog. `Palette` (Console/Palette.cs) owns tokenising (own tokenizer, not System.CommandLine's: its splitter does not report unbalanced quotes), rejection, `Confirmation` and the in-process run; shortcuts and palette share `ConsoleActions.RunAsync`. Positionals go after `--` so a body starting with `-` is safe. `ConsoleHost` ignores keys (q included) while a dialog is the top runnable. T040 drives `Palette` directly, with a real FakeCli runner for dev-1.

**Checkpoint**: the console drives the team; every action is also a `team` command (FR-020).

---

## Phase 6: User Story 4 — Add an agent from a profile (P2)

**Goal**: built-in and custom profiles; add-agent run creating worktree, `agents.json` entry, runner and starting prompt.

**Independent Test**: built-in `tester`, name `tester-2`: worktree `../<project>-tester-2` on `agent/tester-2`, entry in `agents.json`, `tester-2 waiting`, first turn got the starting prompt (quickstart Q8).

### Tests first

- [x] T044 [P] [US4] Tests for `AgentProfile` in `tests/AgentTeam.Cli.Tests/Console/Profiles/AgentProfileTests.cs` per data-model.md `Agent profile` (`name`, `builtIn`, `description`, `role`, `cli`, `model`, `permissions`, `allow`, `deny`, `acceptRisk`, `maxTurnsPerHour`, `permissionTimeoutMinutes`, `turnTimeoutMinutes`, `startingPrompt`) and contracts/profiles.md: `ToAgentEntry(agentName, workdir)` passes the existing `AgentsFile` validation; `trusted` without `acceptRisk` invalid; `description` ≤ 200 chars; `startingPrompt` 1–8 KiB
- [x] T045 [P] [US4] Tests for `ProfileStore` in `tests/AgentTeam.Cli.Tests/Console/Profiles/ProfileStoreTests.cs`: built-in dev/tester/reviewer/lead from the embedded resource with the allow lists of contracts/profiles.md (snapshot test of the prompts); custom profiles in `<DataDirectory>/profiles.json` via `AtomicJsonFile`; built-in names reserved and read-only; invalid custom file → none offered, error reported
- [x] T046 [P] [US4] Tests for `AddAgentRun` in `tests/AgentTeam.Cli.Tests/Console/Profiles/AddAgentRunTests.cs` per data-model.md "Add agent" transitions, with fake git, fake `team up` and fake API: name used or folder existing → refused before any change; `git worktree add <folder> -b agent/<name>` from HEAD; copies untracked `TEAM.md`/`.mcp.json` only; `agents.json` re-read, validated, written whole via temp + rename (`workdir` relative to the project root); waits ≤ 30 s for `waiting`; sends `startingPrompt` as a `human` message; a failure at any step reports done/not-done steps and the command to finish by hand, worktree never removed, `agents.json` whole or untouched
- [x] T047 [P] [US4] Headless tests in `tests/AgentTeam.Cli.Tests/Console/AddAgentViewTests.cs`: `a` opens profile picker; confirmation shows role, CLI, model, permissions, allow/deny, limits, folder, branch, starting prompt; `edits`/`trusted` need the "I grant these permissions" checkbox (FR-015); `P` manages custom profiles; `q` during a run asks to confirm
- [x] T048 [US4] E2E in `tests/AgentTeam.E2E.Tests/ConsoleAddAgentTests.cs` (real git in a temp repo, fake CLI): add `tester-2` from the built-in profile, then repeat → refused before any change (quickstart Q8)

### Implementation

- [x] T049 [P] [US4] Built-in profiles resource `src/AgentTeam.Cli/Templates/profiles.json` (embedded) per contracts/profiles.md
- [x] T050 [US4] `AgentProfile` and `ProfileStore` in `src/AgentTeam.Cli/Console/Profiles/AgentProfile.cs`, `ProfileStore.cs` (T044, T045, T049)
- [x] T051 [US4] `AddAgentRun` in `src/AgentTeam.Cli/Console/Profiles/AddAgentRun.cs` using `AgentsFile` validation and `RunnerCommands` for `up` (T046, T050)
- [x] T052 [US4] Add-agent and profile-management dialogs in `src/AgentTeam.Cli/Console/Views/Dialogs/AddAgentDialog.cs`, `ProfilesDialog.cs` (T047, T051)

As built (US4): the dialogs are built from `FormDialog` (profile picker = a "Profile" field naming one of the offered profiles, then name, folder, base ref) and `ConfirmDialog` (summary + the "I grant these permissions" box for `edits`/`trusted`), driven by `TerminalDialogs.AskAddAgent`/`ManageProfiles`; there are no separate `AddAgentDialog`/`ProfilesDialog` classes, and custom-profile management is two forms (action add/delete, then the profile's fields). A profile name only has the agent-name shape (`lead` is a profile although a reserved agent name). An existing folder is refused (T046) instead of reused. `up` runs with `--accept-wider`: the grant box is the human's confirmation. `AgentsFile.Parse` was added so the profile entry and the whole file are validated by the same code as `team up`. `q` during a run asks first (`ConsoleModel.AddAgentRunning`). Not done here: `f` (forget a project in `folderNotFound`, US2 list) is still unbound.

**Checkpoint**: adding an agent takes under a minute without editing files (SC-003).

---

## Phase 7: User Story 5 — Switch projects on the web board (P3)

**Goal**: the board link carries tokens of the other known projects on the same server; the page shows a switcher.

**Independent Test**: `team board --web` in A: switcher lists A and B, switching shows B's kanban and feed; a link without `p` shows no switcher (quickstart Q12).

### Tests first

- [x] T053 [P] [US5] Tests for the link in `tests/AgentTeam.Cli.Tests/Commands/BoardWebSwitcherTests.cs` (contracts/board-switcher.md): one new board token per other known project on the same origin, fragment `#token=<cur>&p=<pid>.<token>,…`; other servers left out with `Switcher: N projects (M on other servers not included).`; one project → no `p`, output unchanged. *As built*: 6 tests (namespace `CommandsSwitcher`: `Commands` clashes with `AgentTeam.Cli.Commands`); a valid board token of another project gets **403**, not 401 (the page treats both alike); known projects without a human token are not listed (`KnownProjects.List`).
- [x] T054 [P] [US5] Playwright tests in `tests/AgentTeam.Board.Tests/SwitcherTests.cs`: two projects, switch → kanban and feed change, address bar becomes `/board/<pid>` with no fragment, token stored in `sessionStorage`; a `401` token removes its project; no `p` → no switcher. *As built*: 7 tests; also the stream follows the selected project (a message of the old project does not arrive), a reload after a switch keeps the project and the switcher, a token refused after load, and url-unsafe `p` entries ignored. Written after `board.js`, so they never ran red.

### Implementation

- [x] T055 [US5] Switcher tokens in `src/AgentTeam.Cli/Commands/BoardWebCommand.cs` using `KnownProjects.List` (T053). *As built*: `SwitcherTokensAsync` makes one `POST board/access` per other same-origin project with that project's human token (same server URL, origin compared case-insensitively); a project whose token cannot be made, or an unreadable `projects.json`, is left out without failing the command; `Switcher: N projects (M on other servers not included).` only when M > 0; the opened url carries `p` too.
- [x] T056 [US5] Switcher in `src/AgentTeam.Server/Board/wwwroot/board.js`, `index.html`, `board.css` (and `sse.js`/`api.js` for stream restart and per-project token): read fragment once, `sessionStorage`, `<select>` hidden with one project, names from each `board/view`, stop/restart stream on switch, `history.replaceState` (T054). *As built*: `sse.js` unchanged (`openStream(...).close()` plus a new `openStream` is the restart); `api.js` gets `use(projectId, token)` so the modules keep one api object; `feed.js` gets `reset()` (rows and filters), `detail.close()` already existed; `board.js` keeps a registry (`agent-team.board-token.<pid>` plus the list `agent-team.board-projects` in `sessionStorage`) and a `run` counter so answers of the previous project are ignored; a refused token (401/403) removes the project (the current one stays in the list until the user moves on); `p` entries that are not `[A-Za-z0-9_-]` are ignored.

**Checkpoint**: all five stories work independently.

---

## Phase 8: Polish & cross-cutting

- [x] T057 [P] Small terminals in `src/AgentTeam.Cli/Console/Views/`: < 80×20 single column, < 40×10 "terminal too small" notice, never crashes; headless tests at 79×19 and 39×9 in `tests/AgentTeam.Cli.Tests/Console/LayoutTests.cs`
- [x] T058 [P] `f` forgets a `folderNotFound` project from the overview (credentials untouched); test in `tests/AgentTeam.Cli.Tests/Console/ForgetProjectTests.cs`
- [x] T059 [P] Hostile text end to end (quickstart Q11, SC-006): message body with `\e]0;pwned\a`, `\e[31m`, U+202E, U+200B shown as escapes in feed, log and question; test in `tests/AgentTeam.E2E.Tests/ConsoleHostileTextTests.cs`
- [x] T060 [P] Responsiveness (SC-005): 3 projects, 10 agents, 300 messages/min from a fake feed; key reflected ≤ 200 ms (median of N after warm-up, VirtualTimeProvider where possible) in `tests/AgentTeam.Cli.Tests/Console/ResponsivenessTests.cs`
- [x] T061 Two consoles at once: an answer in one disappears from the other within 2 s; covered in `tests/AgentTeam.E2E.Tests/ConsoleOverviewTests.cs`
- [ ] T062 Quickstart Q9 by hand on Linux, WSL, macOS Terminal, Windows Terminal (Q1, Q2, Q6, resize during attach); record results in `specs/006-team-console/research.md` R1 "Not checked"
- [x] T063 [P] Docs: `README.md` (team console, keys), `ROADMAP.md` (006 done, herdr backend next), release notes with binary size
- [ ] T065 Trust confirmation for a config-only origin (006 review, residual): when `KnownProjects.Upsert` finds neither a registry entry nor runner metadata for a project, it accepts the server named by `.team/config.json` for credentials the human already holds. A repository the human opens could name another server. Ask once in the console ("this project says its server is X: use it?") and record the answer; until then the console shows the origin.
- [ ] T064 Full gate: `./scripts/check.sh` green; quickstart Q1–Q12 walked through

> **Polish as built (T057–T061, T063):** T059 (hostile text) and T061 (two consoles) are Cli.Tests-level view tests (`HostileTextViewTests`, `TwoConsolesTests`), not tmux E2E: the escaping and the 2 s disappearance are properties of the views and the feed, and tmux added only load flakes. `f` in the overview forgets all `folderNotFound` projects after one y/n (credentials kept). ROADMAP says "in review"; the web board switcher (US5) is still to come, and release-note binary size is left to the release. T062 and T064 are open. The "q does not exit" flake (T030 `ConsoleAttachTests`, also `ConsoleOverviewTests`) was the tests' observation: under full-suite load tmux reports a dead pane with empty `pane_dead_status` and `pane_dead_signal`. Both tests now run the console under `sh -c '"$@"; echo $? > file'` and assert exit code 0 from the file. Open item: the 20-run loop was not repeated on this final form (the Console* E2E class and one full `check.sh` passed).

---

## Dependencies & Execution Order

- **Setup (T001–T004)**: T003 waits for T-17 in `main`; T001, T002, T004 can start at once.
- **Foundational (T005–T015)**: needs T001; blocks every story. T010 → T011 → T013; T014 → T015.
- **US1 (T016–T025)**: needs Foundational and T003 (T-17 types). MVP.
- **US2 (T026–T035)**: needs Foundational; independent of US1 except sharing `ConsoleHost` (T025 before T034).
- **US3 (T036–T043)**: needs Foundational; actions reuse T023's `Actions.cs` (same file: after T023).
- **US4 (T044–T052)**: needs T010 (`AtomicJsonFile`); otherwise independent; T052 after T043 (dialogs folder conventions).
- **US5 (T053–T056)**: needs T011 only; fully independent of the console views — can run in parallel with US1.
- **Polish**: after the stories it touches.

## Parallel examples

- After T001: T002, T004, T005, T006, T007, T008, T009 together (all different files).
- US1 tests: T016, T017, T018, T019 together; then T021/T022 in parallel, T023, T024.
- US4: T044, T045, T046, T047 together; T049 in parallel with them.
- US5 (T053–T056) can go to a second developer as soon as T011 is merged.

## Team split (suggestion for the lead)

- **fe-dev**: T-17 first, then Phase 1–3 (foundations + US1 MVP), then US2.
- **be-dev**: US5 (CLI link + `board.js`) after T011, then US4.
- **tester**: verifies each checkpoint with the quickstart rows, owns T020/T030/T040/T048 E2E reviews and T062 platform checks with the human.
- **pr-reviewer**: one review per phase PR.

## Implementation Strategy

1. **MVP**: Setup + Foundational + US1 → one-key answers across projects. Stop and validate with Q1–Q4.
2. Then US2 (Q5, Q6) → US3 (Q7) → US4 (Q8) → US5 (Q12, can run in parallel from T011) → Polish (Q9–Q11).
3. Each phase is a branch from the previous merge, green gate, one PR.
