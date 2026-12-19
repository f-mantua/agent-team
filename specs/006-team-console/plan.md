# Implementation Plan: Team Console

**Branch**: `feat/006-team-console` | **Date**: 2026-12-15 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `/specs/006-team-console/spec.md`

## Summary

`team console` is a Terminal.Gui v2 application inside the `team` CLI for the human: an
all-projects overview with pending permission questions answered by one key, a project view
(agents, board, live feed), an agent view (live log, attach full screen and back), shortcuts and a
palette that runs the `team` grammar in-process as `human`, and adding agents from built-in or
custom profiles. Local files give runner state and questions; the existing REST API and SSE stream
give board and feed. A local `projects.json` lists the projects the human uses. The web board gets
a project switcher through extra board tokens in the link's fragment. No server, protocol or
storage change. Toolkit spike and decisions: [research.md](research.md).

## Technical Context

**Language/Version**: C# / .NET 11 (CLI, tests).

**Primary Dependencies**: **Terminal.Gui 2.6.0** (new, MIT; R1). Existing: System.CommandLine 3.0.0
(also `CommandLineParser.SplitCommandLine` for the palette), the CLI's `TeamApiClient` (REST + SSE).

**Storage**: none on the server. Local, owner-only: `projects.json` (contracts/known-projects.md),
`profiles.json` (contracts/profiles.md); reads 005 runner files.

**Testing**: xUnit v3. Unit tests for model, palette rules, known projects, profiles, add-agent
steps (fake git and process host), `ConsoleText`; view tests headless with Terminal.Gui's testing
input injection and `VirtualTimeProvider`; E2E (`tests/AgentTeam.E2E.Tests`) with TestServer, the
fake CLI and, for attach and one-key answers, tmux (skipped where missing); Playwright for the
board switcher.

**Target Platform**: Linux (incl. WSL), macOS, Windows; the five release RIDs (R1: native
dependency present for all).

**Project Type**: CLI (new interactive command in `AgentTeam.Cli`) + a small change to the board's
static JavaScript.

**Performance Goals**: first paint ≤ 1 s; state changes visible ≤ 2 s (SC-002); key reflected
≤ 200 ms with 3 projects / 10 agents and a busy feed (SC-005).

**Constraints**: the console adds no server operation (FR-020); same rules as the matching commands
by reuse, not by copy; agent text never reaches the terminal unescaped (FR-018); single-file binary
grows ≤ 5 MB (measured +2.3 MB).

**Scale/Scope**: ≤ 10 projects, ≤ 30 agents, feeds of hundreds of messages per minute.

## Constitution Check

| Principle | Status |
|---|---|
| I Protocol-First | Protocol unchanged (1.1). No new message type: answers are `answer`, starting prompts are ordinary messages from `human`. |
| II One Core, thin adapters | The console is another thin surface: palette = `CliApp` in-process, actions call the same command code (`RunnerCommands`, `AttachSession`, `TeamApiClient`). No domain rule in the console; no server operation added (FR-020). Profiles produce `agents.json` entries validated by the existing `AgentsFile` rules. |
| III Agent-Agnostic | Profiles for both `claude` and `copilot`; attach goes through the 005 adapters. Everything the console does stays possible with the CLI (FR-020). Agents never use the console (refused in agent sessions). |
| IV TDD | Every task in tasks.md test-first; view logic kept in a model tested without a terminal; E2E per user story (US1–US4 in the console, US5 in Playwright). |
| V Local-First, Simplicity | Local files + existing endpoints; the server stays loopback-only. One new dependency, justified below. |
| VI Durability/Observability | Read-only on messages; every console action is an existing operation, so it is already logged by the server or the runner. |
| VII Human in Command | This feature is the human's cockpit: one-key answers, attach, stop now, directives. Attach keeps the 005 rules (never two processes on a session). |

**Post-design re-check (after Phase 1)**: unchanged — the contracts add only local files and a
fragment format; no Core or server change appeared during design.

## Project Structure

### Documentation (this feature)

```text
specs/006-team-console/
├── spec.md, checklists/requirements.md
├── plan.md              # this file
├── research.md          # R1–R8 (R1 = toolkit spike)
├── data-model.md
├── quickstart.md        # Q1–Q12
├── contracts/
│   ├── cli.md           # team console, changed commands, palette rules
│   ├── console-ui.md    # views and keys
│   ├── known-projects.md
│   ├── profiles.md
│   └── board-switcher.md
└── tasks.md             # /speckit-tasks
```

### Source Code (repository root)

```text
src/AgentTeam.Cli/
  Config/
    KnownProjects.cs          projects.json (upsert, forget, list, discover)
    AtomicJsonFile.cs         lock + temp + rename, owner-only (extracted from CredentialStore, reused)
  Console/
    ConsoleCommand.cs         `team console [--add]`, guards (agent session, terminal)
    ConsoleHost.cs            create → run → dispose loop; attach hand-off (R1, R2)
    Model/ConsoleModel.cs     projects, questions, view, selections (survives attach)
    Model/ProjectFeed.cs      per-project snapshot + SSE + backoff (R4)
    Model/RunnerWatcher.cs    runner files → RunnerView/PendingQuestion every 500 ms
    Palette.cs                tokenise, reject rules, in-process CliApp run (R5)
    Actions.cs                y/n, start/stop/restart, message, directive, task (reuse command code)
    Profiles/AgentProfile.cs, ProfileStore.cs, AddAgentRun.cs (R6)
    ConsoleText.cs            escaping (R8)
    Views/OverviewView.cs, ProjectView.cs, AgentView.cs, PaletteView.cs, Dialogs/*.cs, HelpView.cs
  Runner/LogFollower.cs       moved out of LogsCommand (R4)
  Templates/profiles.json     built-in profiles
  Commands/InitCommand.cs, RunnerCommands.cs   + KnownProjects.Upsert
  Commands/BoardWebCommand.cs                  + switcher tokens (R7)
src/AgentTeam.Server/Board/wwwroot/board.js, index.html   switcher
tests/AgentTeam.Cli.Tests/Console/…           unit + headless view tests
tests/AgentTeam.E2E.Tests/Console*.cs         E2E (tmux where available)
tests/AgentTeam.Board.Tests/…                 Playwright switcher test
Directory.Packages.props                      Terminal.Gui 2.6.0
```

**Structure Decision**: everything in the existing CLI project under a new `Console/` folder (the
console needs `CliApp`, runner code and the API client, all internal to the CLI); views are thin
over `ConsoleModel`, so most tests run without a terminal.

## Order of work

The team is one developer (the architect) for now, so the plan is a sequence, each step a green,
mergeable commit series on `feat/006-team-console`:

0. Prerequisite done: PR #17 (005.1, `permission.json` gains `expired`) is in `main` (af6fe03) and
   this branch is rebased on it. T-17 (R-01, PR #24, 7d37c47) is in `main` too: `LogFollower` is not
   written; the console reads logs with `AgentTeam.Runner.RunnerLog` (tail, last turns) and formats
   events with `AgentTeam.Cli.Runner.RunnerEventText`, and runner rows with `RunnerStatusReader` (`RunnerStatusView`), the
   same code `team logs` and `team runners` use (T003).
1. Foundations: `AtomicJsonFile`, `KnownProjects` (+ init/up/restart upsert), `ConsoleText`,
   `LogFollower` extraction, Terminal.Gui reference and headless test harness.
2. US1 (P1): `ConsoleCommand` guards, `RunnerWatcher`, question list, `y`/`n`, overview view. → MVP.
3. US2 (P1): `ProjectFeed`, project view, agent view, attach hand-off in `ConsoleHost`.
4. US3 (P2): `Palette`, `Actions`, shortcuts, dialogs, help.
5. US4 (P2): profiles, `AddAgentRun`, profile management.
6. US5 (P3): board switcher (CLI tokens + `board.js`).
7. Polish: small-terminal layouts, offline/backoff, Q9 platform checks, README/ROADMAP, release
   notes (binary size).

## Complexity Tracking

| Item | Why needed | Simpler alternative rejected because |
|---|---|---|
| New dependency Terminal.Gui (+2.3 MB) | focus, lists, dialogs, text input and Windows input in a terminal UI | Spectre.Console has no input widgets; hand-made ANSI UI is the same work, less tested |
| Dispose/recreate the UI around attach | the child must own the terminal and stdin | no supported suspend API for a child (R1); an embedded terminal emulator is the herdr backend's job |
| Local `projects.json` | the console must know folders and servers; credentials hold neither | disk scanning is slow and surprising; the server's project list is unauthenticated and folder-less |
| Several board tokens in one link | the page can only call its own origin and the server has no cross-project human identity | a "my projects" endpoint needs a new auth concept (v3) |
