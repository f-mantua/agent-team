# Tasks: Pull requests on tasks

**Input**: [spec.md](spec.md), [plan.md](plan.md), [data-model.md](data-model.md), [contracts/pull-requests.md](contracts/pull-requests.md), [research.md](research.md)

Every test task is seen failing before the task after it starts. `[P]`: can run in parallel. No test contacts GitHub.
Sizes are checked against `docs/review-checklist.md` when a slice starts; the plan says which files must not grow.

## Slice 1a: the mark Released (foundation)

The human chose the closed column (T009). The human then approved releasing by hand too (T007, T008), built after slice 1b.

- [x] T001 Protocol 2.1 in `docs/protocol/v2.md` and `docs/protocol/message.schema.json`: the optional field `releasedAt`
- [x] T002 Tests in `tests/AgentTeam.Core.Tests/Services/TaskReleaseTests.cs`: only in done, reopened, assigned, a mark older than the last change of state does not count; version 2.1 in `tests/AgentTeam.Core.Tests/ProtocolTests.cs`
- [x] T003 `src/AgentTeam.Core/Services/TaskRelease.cs`, `TaskService.cs`, `src/AgentTeam.Contracts/Dtos/Tasks.cs`; data-model.md `Task.releasedAt`
- [x] T004 Tests in `tests/AgentTeam.Storage.Sqlite.Tests/ReleasedMarkStorageTests.cs`: migration 0008 on a database with tasks; plan.md "Tests for older versions" 3 and 4
- [x] T005 `src/AgentTeam.Storage.Sqlite/Migrations/0008_task_released.sql`, `Repositories/SqliteTaskRepository.cs`; data-model.md `Task.releasedAt`
- [x] T006 Tests in `tests/AgentTeam.Server.Tests/Rest/ReleasedTaskOlderClientTests.cs` (plan.md "Tests for older versions" 1 and 2) and `tests/AgentTeam.Cli.Tests/TaskCommandsTests.cs`, then "released" in `team board` and `team task show` (`src/AgentTeam.Cli/Commands/TaskCommands.cs`)
- [x] T007 Tests in Core and in `tests/AgentTeam.Server.Tests`: only in done, repeated, several at once and all or nothing, history, no message, errors; then releasing by hand in `ReleaseService.cs`, `src/AgentTeam.Server/Rest/TasksEndpoints.cs`, `src/AgentTeam.Server/Mcp/TaskTools.cs`
- [x] T008 Tests, then code: `team task release` (`src/AgentTeam.Cli/Commands/PullRequestCommands.cs`)
- [ ] T009 After T-59 and T-89 are merged. Tests in `tests/AgentTeam.Board.Tests`, then `src/AgentTeam.Server/Board/wwwroot/kanban.js` and `detail.js`: the column Released, closed by default, by keyboard and at 360 px; the mark in the detail

**Checkpoint**: the mark is stored, shown and removed correctly, and older versions go on working. Until T009 the board shows
released tasks in done.

## Slice 1b: links and what waits for a merge (US1)

**Independent test**: one PR on four tasks in done; four marks, one entry in the list.

- [x] T010 [P] [US1] Tests in `tests/AgentTeam.Core.Tests/Domain/PullRequestAddressTests.cs`: accepted, normalized and refused addresses
- [x] T011 [US1] `src/AgentTeam.Core/Domain/PullRequestAddress.cs`, following data-model.md `PullRequest.url`, `PullRequest.repository` and `PullRequest.number`
- [x] T012 [P] [US1] Tests: repository contract for both stores in `tests/AgentTeam.Core.Tests/RepositoryContracts`, migration 0009 on a database with tasks
- [x] T013 [US1] `src/AgentTeam.Storage.Sqlite/Migrations/0009_pull_requests.sql`, `Repositories/SqlitePullRequestRepository.cs`, the in-memory double in its own file in `tests/AgentTeam.TestSupport`; data-model.md `PullRequest.state`, `PullRequest.problem`
- [x] T014 [US1] Tests in `tests/AgentTeam.Core.Tests/Services/PullRequestLinkTests.cs`: link, repeat, remove, limits, all or nothing, history, no message; `mergeStatus` as a table of states
- [x] T015 [US1] `src/AgentTeam.Core/Services/PullRequestService.cs` and `MergeRule.cs`; data-model.md `Task.pullRequests`, `Task.mergeStatus`, `PullRequestCheckStatus.upToDate`
- [x] T016 [P] [US1] Tests: REST and MCP contract, board links only read
- [x] T017 [US1] `src/AgentTeam.Server/Rest/PullRequestsEndpoints.cs`, `src/AgentTeam.Server/Mcp/PullRequestTools.cs`, `src/AgentTeam.Contracts/Dtos/PullRequests.cs`
- [x] T018 [US1] Tests, then code: `team task link|unlink`, `team pr list`, PRs in `team task show` (`src/AgentTeam.Cli/Commands`, `Client/PullRequestClient.cs`)
- [ ] T019 [US1] After T-59 and T-89. Tests, then code: the mark on card and detail, the list, "not up to date" (`src/AgentTeam.Server/Board/wwwroot/pullrequests.js`), also at 360 px and by keyboard. Here and in the detail of T009, addresses are shown without the characters that reverse text (such as U+202E), as the CLI does
- [x] T020 [US1] `src/AgentTeam.Cli/Templates/TEAM.md`: when to link a PR, what done and Released mean
- [x] T021 [US1] E2E: quickstart.md 1, without the board (its part comes with T019)

**Checkpoint**: the human sees what waits for a merge.

## Slice 2: the check (US2)

**Independent test**: with the fake `gh`, two checks after a merge; the first releases the tasks, the second changes nothing.

- [x] T022 [P] [US2] Tests in `tests/AgentTeam.Core.Tests/Services/MergeReportTests.cs`: the rule that releases, from done and from review, repeated and simultaneous reports, reopened task, several PRs, closed, merged is final
- [x] T023 [US2] Recording a report in one write in `src/AgentTeam.Core/Services`; data-model.md `PullRequest.mergeCommit`, `PullRequest.mergedAt`, `PullRequestCheckStatus.lastProblem`
- [x] T024 [US2] Tests, then code: the reports route, its limits and errors
- [x] T025 [P] [US2] Tests in `tests/AgentTeam.Cli.Tests/PullRequests/GitHubReaderTests.cs`: the recorded answers of research.md, a draft, no status line, other statuses, broken text, time out, no `gh`; nothing printed by `gh` gets out
- [x] T026 [US2] `src/AgentTeam.Cli/PullRequests/GitHubReader.cs`
- [x] T027 [US2] Tests, then code: `PullRequestCheck.cs` and `team pr check`, exit codes and texts
- [ ] T028 [US2] E2E with a fake `gh`: quickstart.md 2 to 6

**Checkpoint**: one command brings the board up to date.

## Slice 3: the periodic check (US3)

**Independent test**: a merge made while nothing runs is recorded at the next start, with no turn and no message.

- [ ] T029 [P] [US3] Tests, then code: the switch, for the human's session only (REST, `team pr periodic`)
- [ ] T030 [US3] Tests in `tests/AgentTeam.Cli.Tests/PullRequests/PeriodicCheckTests.cs` on a controlled clock: at the start, every 5 minutes, once per PC, off, no open PR, a failure does not stop it
- [ ] T031 [US3] `src/AgentTeam.Cli/PullRequests/PeriodicCheck.cs` and `CheckTurn.cs`
- [ ] T032 [US3] Move the start of a runner out of `src/AgentTeam.Cli/Commands/RunnerCommands.cs` (no change of behaviour), then start the check there and in the console
- [ ] T033 [US3] Tests, then code: `team doctor` says whether `gh` is there and signed in, when the switch is on
- [ ] T034 [US3] E2E: quickstart.md 7 and 8

## Last

- [ ] T035 README: the feature, and what the check needs
- [ ] T036 The tester follows "Going back to the previous version" in quickstart.md
- [ ] T037 The human follows "With GitHub" in quickstart.md

## Order

1a, then 1b, 2 and 3: each needs the one before. Inside a slice, `[P]` tasks touch different files. T009 and T019 wait for
T-59 and T-89, and the rest of their slices does not wait for them. The smallest release is 1a with 1b.
