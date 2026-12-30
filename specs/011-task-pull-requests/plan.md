# Implementation Plan: Pull requests on tasks

**Branch**: `docs/t88-pr-link-spec` (documents) | **Date**: 2026-12-30 | **Spec**: [spec.md](spec.md)

**Input**: the spec with the human's four decisions of 2026-12-30, and the architect's decision on compatibility.

## Summary

The server keeps the PRs linked to tasks and the last known state of each. It gets facts about them ("merged, with this
commit") and applies one rule that moves finished tasks to the new state `merged`. It never contacts GitHub.

The facts come from the user's PC: `team pr check` reads each PR through the signed-in `gh` and reports to the server.
The periodic check is the same code on a timer, beside a runner or the console.

## Technical Context

**Language/Version**: C# latest, .NET 11, nullable, warnings as errors; plain JavaScript modules for the board

**Primary Dependencies**: none new. `gh` is an optional program on the user's PC, found on PATH at run time

**Storage**: SQLite, migration `0008_pull_requests.sql` (0008 is free on every branch known here)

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
| II. One Core, thin adapters | Linking, the closing rule and the marks are in Core. The CLI only reads `gh` and reports. Showing `done` to an older client is presentation, so it stays in the server's REST adapter |
| III. Agent-Agnostic | Linking, unlinking and listing exist in CLI and MCP. **Exception**: checking is CLI only, see Complexity Tracking |
| IV. TDD | In `tasks.md` each test task will come before its implementation |
| V. Local-First, YAGNI | `gh` is optional: without it everything works except the check. No provider abstraction for other hosts, only a place to add one |
| VI. Durability | Links, removals and moves are in the task history and are events. PRs are not deleted |
| VII. Human in Command | Only the human turns the periodic check on. A person's move is never overwritten |
| VIII. Maintainability | Seven files involved are over 400 lines or near it: see "Files that must not grow" |

Checked again after the design: same result, one exception.

## Design

Details: [data-model.md](data-model.md), [contracts/pull-requests.md](contracts/pull-requests.md). Choices and
alternatives: [research.md](research.md).

1. **One write decides.** Recording a merge and moving its tasks happen in one database write, which also makes two checks at once harmless.
2. **Only a new merge moves a task.** The rule runs when a PR changes to merged, never on a PR already recorded. That covers repeated checks and reopened tasks with no extra memory.
3. **Links in the history need no new shape.** An assignment is already a history entry whose state does not change, with a reason. A link and a removal use the same form.
4. **Older clients.** The client sends the protocol version it knows. Without it, or below 2.1, the server writes `done` where the state is `merged`.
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
src/AgentTeam.Contracts/         Enums.cs (Merged, version 2.1), Dtos/PullRequests.cs, Dtos/Tasks.cs, Routes.cs
src/AgentTeam.Core/              Domain/PullRequestAddress.cs, Services/PullRequestService.cs, Services/MergeRule.cs,
                                 Services/TaskService.cs (two transitions), Abstractions/IStore.cs
src/AgentTeam.Storage.Sqlite/    Migrations/0008_pull_requests.sql, Repositories/SqlitePullRequestRepository.cs
src/AgentTeam.Server/            Rest/PullRequestsEndpoints.cs, Rest/OlderClients.cs, Mcp/PullRequestTools.cs,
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
| `TaskService.cs` | 305 | Only the table of allowed moves changes |

T-72 and the other refactorings may move these numbers. They are measured again when each slice starts.

## Tests for older clients (asked by the architect)

A request without the version header stands for every client released so far. For REST:

1. Reads a task in merged, alone, in a list and on the board: it gets `done`, also in the history and as the last change.
2. Filters by `done`: it gets the tasks in done and in merged.
3. Moves a task to merged: refused with `client_too_old`. The task does not change, and the message says to update.
4. Reopens a task in merged: it works, as from done.
5. The same requests with version 2.1 get and accept `merged`. A malformed version counts as an older client.
6. The answer to an older client is read by the 2.0 form of the task type, kept in the tests, to prove that it can be parsed.

The CLI of today refuses the word `merged` by itself before it asks the server, listing the states it knows. That is
clear enough, and cannot be changed in versions already released.

## Contact points with T-61

T-88 does not grow for it. T-61 finds here:

- `merged` as one of the states that end a task. Its "closed with a reason" must be designed together with it: same column or not, same reopening, same treatment in dependencies and in "hide finished";
- one function that says whether a state counts as finished, introduced here and used by dependencies and the board, to extend instead of copying;
- the task's `mergeStatus`, from which it can write the line "PR not merged yet".

## Slices

Each slice is handed off on its own, with its tests green and useful as it is.

| Slice | Content | Requirements | Size (estimate) |
|---|---|---|---|
| 1a | Protocol 2.1, the state merged by hand, older clients, CLI, MCP and the board column | FR-024 to FR-027 | S |
| 1b | Links, marks, the list on board and CLI, text for agents in `TEAM.md` | FR-001 to FR-011 | M |
| 2 | Reading `gh`, `team pr check`, the closing rule | FR-012 to FR-015, FR-017 to FR-023 | M |
| 3 | The periodic check, its switch, `team doctor` | FR-016 | S |

1a starts with the server, CLI and MCP. The board parts of 1a and 1b touch `kanban.js` and `detail.js`, and are made after
T-59 and T-89 are merged (architect's decision).

## Risks

- **What `gh` prints** may differ between versions. The reader accepts only the fields it needs, treats everything else as "unexpected answer" and moves nothing. The architect recorded real answers (research.md). A draft and a missing connection could not be reproduced, so their tests rest on what is documented.
- **An old runner beside a new server** goes on working, but does not check PRs. The board then says that the state is not up to date.
- **Database**: once a task is in merged, an older server cannot read it. Going back to an older version needs the backup, and the release notes say so.

## Complexity Tracking

| Exception | Why needed | Simpler alternative rejected because |
|---|---|---|
| Checking PRs has no MCP tool (principle III) | An MCP tool runs in the server, which has neither `gh` nor the user's sign-in, and must not have them (FR-015) | A tool that accepts facts would let an agent report a merge without any check. Approved by the architect on 2026-12-30 |
