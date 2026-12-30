# Implementation Plan: Pull requests on tasks

**Branch**: `docs/t88-pr-link-spec` (documents) | **Date**: 2026-12-30 | **Spec**: [spec.md](spec.md)

**Input**: the spec with the human's four decisions of 2026-12-30. Changed the same day: Released is a mark on a task in done, not a state. No code before the architect has reviewed this version.

## Summary

The server keeps the PRs linked to tasks and the last known state of each. It gets facts about them ("merged, with this
commit") and applies one rule that marks finished tasks as Released. It never contacts GitHub.

The facts come from the user's PC: `team pr check` reads each PR through the signed-in `gh` and reports to the server.
The periodic check is the same code on a timer, beside a runner or the console.

## Technical Context

**Language/Version**: C# latest, .NET 11, nullable, warnings as errors; plain JavaScript modules for the board

**Primary Dependencies**: none new. `gh` is an optional program on the user's PC, found on PATH at run time

**Storage**: SQLite, migrations `0008_task_released.sql` (one nullable column) and `0009_pull_requests.sql` (new tables). Both numbers are free on every branch known here

**Testing**: xUnit v3 on Microsoft Testing Platform, `FakeTimeProvider`, `InMemoryTeamStore`, Playwright for the board, a fake `gh` program that gives the recorded answers of research.md for end to end. No test contacts GitHub

**Target Platform**: Linux (WSL included), Windows, macOS

**Project Type**: server, CLI and web board in one solution

**Performance Goals**: a merge shows within 10 minutes with the periodic check on (SC-002)

**Constraints**: no model turn, no message to agents, no GitHub credential outside `gh`; a project without PRs sees no change

**Scale/Scope**: tens of open PRs in a project; at most 20 PRs on a task and 50 tasks in one link command

## Constitution Check

| Principle | How the plan meets it |
|---|---|
| I. Protocol-First | Protocol 2.1, a minor version, is written in `docs/protocol/v2.md` before the code |
| II. One Core, thin adapters | Linking, the closing rule and the marks are in Core. Whether a mark counts is decided there too. The CLI only reads `gh` and reports |
| III. Agent-Agnostic | Linking, unlinking, listing and releasing by hand exist in CLI and MCP. **Exception**: checking is CLI only, see Complexity Tracking |
| IV. TDD | In `tasks.md` each test task comes before its implementation |
| V. Local-First, YAGNI | `gh` is optional: without it everything works except the check. No provider abstraction for other hosts, only a place to add one |
| VI. Durability | Links, removals and releases are in the task history and are events. PRs are not deleted |
| VII. Human in Command | Only the human turns the periodic check on. A person's move is never overwritten |
| VIII. Maintainability | Seven files involved are over 400 lines or near it: see "Files that must not grow" |

Checked again after the design: same result, one exception.

## Design

Details: [data-model.md](data-model.md), [contracts/pull-requests.md](contracts/pull-requests.md). Choices and
alternatives: [research.md](research.md).

1. **One write decides.** Recording a merge and releasing its tasks happen in one database write, which also makes two checks at once harmless.
2. **Only a new merge releases a task.** The rule runs when a PR changes to merged, never on a PR already recorded. That covers repeated checks and reopened tasks with no extra memory.
3. **Links in the history need no new shape.** An assignment is already a history entry whose state does not change, with a reason. A link, a removal and a release use the same form.
4. **The mark is only a time.** `releasedAt` on the task, valid while the task stays in done. PR and commit are on the link and in the history, so they are not stored twice. Clients and servers that do not know the field see a task in done.
5. **The PC agrees with itself through a file.** Several runners share a lock and the time of the last check in the data folder, so the check runs once per PC even while the server is restarting.

## Project Structure

### Documentation

```text
specs/011-task-pull-requests/
├── spec.md, plan.md, research.md, data-model.md, quickstart.md, tasks.md
├── contracts/pull-requests.md      # protocol 2.1, REST, MCP, CLI, reading gh
└── checklists/requirements.md
```

### Source Code

```text
src/AgentTeam.Contracts/         Enums.cs (version 2.1), Dtos/PullRequests.cs, Dtos/Tasks.cs, Routes.cs
src/AgentTeam.Core/              Domain/PullRequestAddress.cs, Services/PullRequestService.cs, Services/MergeRule.cs,
                                 Services/TaskRelease.cs (when a mark counts, releasing by hand),
                                 Services/TaskService.cs (reopening clears the mark), Abstractions/IStore.cs
src/AgentTeam.Storage.Sqlite/    Migrations/0008_task_released.sql, Migrations/0009_pull_requests.sql,
                                 Repositories/SqliteTaskRepository.cs, Repositories/SqlitePullRequestRepository.cs
src/AgentTeam.Server/            Rest/PullRequestsEndpoints.cs, Rest/TasksEndpoints.cs, Mcp/PullRequestTools.cs,
                                 Board/wwwroot/pullrequests.js, kanban.js, detail.js
src/AgentTeam.Cli/               PullRequests/{GitHubReader,PullRequestCheck,PeriodicCheck,CheckTurn}.cs,
                                 Client/PullRequestClient.cs, Commands/PullRequestCommands.cs, Commands/TaskCommands.cs
tests/                           beside each project, plus tests/AgentTeam.E2E.Tests
```

**Structure Decision**: the existing projects; no new one.

### Files that must not grow

| File | Lines on 51fc89d | How |
|---|---|---|
| `RunnerLoop.cs` | 1398 | Not touched: the periodic check runs beside the loop |
| `RunnerCommands.cs` | 674 | One call starts the check. The start of a runner moves to its own type first, so the file shrinks |
| `board.js` | 562 | The list is a module of its own; the wiring lines are offset by moving the event routing for tasks into a module |
| `InMemoryTeamStore.cs` | 501 | The new repository's test double is its own file |
| `TeamApiClient.cs` | 467 | `PullRequestClient` is a separate type that uses the client |
| `ConsoleHost.cs` | 338 | One call |
| `TaskService.cs` | 305 | Reopening clears the mark, and the task sent out gets one field. Releasing is a type of its own |

T-72 and the other refactorings may move these numbers. They are measured again when each slice starts.

## Tests for older versions

Nothing is translated for older versions, so the tests prove that nothing is needed:

1. **Older client**: the 2.0 form of the task type, kept in the tests, reads a released task alone, in a list and in the board view, and finds it in done.
2. **Older client reopens** a released task: it works, and the mark is gone.
3. **Older server**: on a database with both migrations and a released task, the task statements of today, kept in the tests, read, add and change tasks.
4. **Forward again**: a task reopened and finished by those older statements is not shown as released, although the column still has a time. One that was not touched still is.
5. By hand, before the release: the previous server version on a copy of a real database (quickstart.md).

## Contact points with T-61

T-88 does not grow for it. T-61 finds here:

- a mark on a task in done, which leaves the states alone. Its "closed with a reason" can follow the same pattern: same reopening, and a place on the board beside the released ones;
- the task's `mergeStatus`, from which it can write the line "PR not merged yet".

## Slices

Each slice is handed off on its own, with its tests green and useful as it is.

| Slice | Content | Requirements | Size (estimate) |
|---|---|---|---|
| 1a | Protocol 2.1, the mark Released by hand, tests for older versions, CLI, MCP, and the released tasks apart on the board | FR-024 to FR-027 | S |
| 1b | Links, marks, the list on board and CLI, text for agents in `TEAM.md` | FR-001 to FR-011 | M |
| 2 | Reading `gh`, `team pr check`, the closing rule | FR-012 to FR-015, FR-017 to FR-023 | M |
| 3 | The periodic check, its switch, `team doctor` | FR-016 | S |

1a starts with the server, CLI and MCP. The board parts of 1a and 1b touch `kanban.js` and `detail.js`, and are made after
T-59 and T-89 are merged (architect's decision). Until then the board shows released tasks in done, as an older one does.

**The released tasks on the board** (chosen by the human): the last column, Released, closed by default. Closed, it is narrow and shows only the
number; open, it lists the tasks, latest first. It closes again when the page is reloaded, as "hide done" does. A separate archive page was
rejected: it needs navigation of its own and hides how much was released.

## Risks

- **What `gh` prints** may differ between versions. The reader accepts only the fields it needs, treats everything else as "unexpected answer" and changes no task. The architect recorded real answers (research.md). A draft and a missing connection could not be reproduced, so their tests rest on what is documented.
- **An old runner beside a new server** goes on working, but does not check PRs. The board then says that the state is not up to date.

## Complexity Tracking

| Exception | Why needed | Simpler alternative rejected because |
|---|---|---|
| Checking PRs has no MCP tool (principle III) | An MCP tool runs in the server, which has neither `gh` nor the user's sign-in, and must not have them (FR-015) | A tool that accepts facts would let an agent report a merge without any check. Approved by the architect on 2026-12-30 |
