# Tasks: Pull requests on tasks

**Input**: [spec.md](spec.md), [plan.md](plan.md), [data-model.md](data-model.md), [contracts/pull-requests.md](contracts/pull-requests.md), [research.md](research.md)

Every test task is seen failing before the task after it starts. `[P]`: can run in parallel. No test contacts GitHub.
Sizes are checked against `docs/review-checklist.md` when a slice starts; the plan says which files must not grow.

## Slice 1a: the state merged (foundation)

- [ ] T001 Protocol 2.1 in `docs/protocol/v2.md` and `docs/protocol/message.schema.json`: the state merged, the version header, `client_too_old`
- [ ] T002 Tests in `tests/AgentTeam.Core.Tests/Services/MergedStateTests.cs`: allowed and refused moves (data-model.md Task), no message sent, merged counts as finished for dependencies; version 2.1 in `tests/AgentTeam.Core.Tests/ProtocolTests.cs`
- [ ] T003 `src/AgentTeam.Contracts/Enums.cs`, `src/AgentTeam.Core/Services/TaskService.cs`, `src/AgentTeam.Core/Services/WebBoardService.cs`: the state, its moves, one function for "finished"
- [ ] T004 Tests in `tests/AgentTeam.Server.Tests/Rest/OlderClientTests.cs`: the six cases of plan.md "Tests for older clients"
- [ ] T005 `src/AgentTeam.Server/Rest/OlderClients.cs` and the task and board routes; the header in `src/AgentTeam.Cli/Client/TeamApiClient.cs` without growing it
- [ ] T006 [P] Tests, then texts: `merged` in `team task move`, `team task list --status` and the MCP tools (`src/AgentTeam.Cli/Commands/TaskCommands.cs`, `src/AgentTeam.Server/Mcp/TaskTools.cs`)
- [ ] T007 After T-59 and T-89 are merged. Tests in `tests/AgentTeam.Board.Tests`, then `src/AgentTeam.Server/Board/wwwroot/kanban.js` and `detail.js`: the column merged after done, the move, "hide finished", the version header in `api.js`

**Checkpoint**: a task can be moved to merged and reopened by hand; an older client goes on working. Until T007, tasks in
merged are not visible on the board, so the slice is not released without it.

## Slice 1b: links and what waits for a merge (US1)

**Independent test**: one PR on four tasks in done; four marks, one entry in the list.

- [ ] T008 [P] [US1] Tests in `tests/AgentTeam.Core.Tests/Domain/PullRequestAddressTests.cs`: accepted, normalized and refused addresses
- [ ] T009 [US1] `src/AgentTeam.Core/Domain/PullRequestAddress.cs`, following data-model.md `PullRequest.url`, `PullRequest.repository` and `PullRequest.number`
- [ ] T010 [P] [US1] Tests: repository contract for both stores in `tests/AgentTeam.Core.Tests/RepositoryContracts`, migration 0008 on a database with tasks
- [ ] T011 [US1] `src/AgentTeam.Storage.Sqlite/Migrations/0008_pull_requests.sql`, `Repositories/SqlitePullRequestRepository.cs`, the in-memory double in its own file in `tests/AgentTeam.TestSupport`; data-model.md `PullRequest.state`, `PullRequest.problem`
- [ ] T012 [US1] Tests in `tests/AgentTeam.Core.Tests/Services/PullRequestLinkTests.cs`: link, repeat, remove, limits, all or nothing, history, no message; `mergeStatus` as a table of states
- [ ] T013 [US1] `src/AgentTeam.Core/Services/PullRequestService.cs` and `MergeRule.cs`; data-model.md `Task.pullRequests`, `Task.mergeStatus`, `PullRequestCheckStatus.upToDate`
- [ ] T014 [P] [US1] Tests: REST and MCP contract, board links only read
- [ ] T015 [US1] `src/AgentTeam.Server/Rest/PullRequestsEndpoints.cs`, `src/AgentTeam.Server/Mcp/PullRequestTools.cs`, `src/AgentTeam.Contracts/Dtos/PullRequests.cs`
- [ ] T016 [US1] Tests, then code: `team task link|unlink`, `team pr list`, PRs in `team task show` (`src/AgentTeam.Cli/Commands`, `Client/PullRequestClient.cs`)
- [ ] T017 [US1] After T-59 and T-89. Tests, then code: the mark on card and detail, the list, "not up to date" (`src/AgentTeam.Server/Board/wwwroot/pullrequests.js`), also at 360 px and by keyboard
- [ ] T018 [US1] `src/AgentTeam.Cli/Templates/TEAM.md`: when to link a PR, what done and merged mean
- [ ] T019 [US1] E2E: quickstart.md 1

**Checkpoint**: the human sees what waits for a merge.

## Slice 2: the check (US2)

**Independent test**: with the fake `gh`, two checks after a merge; the first moves the tasks, the second changes nothing.

- [ ] T020 [P] [US2] Tests in `tests/AgentTeam.Core.Tests/Services/MergeReportTests.cs`: the closing rule, repeated and simultaneous reports, reopened task, several PRs, closed, merged is final
- [ ] T021 [US2] Recording a report in one write in `src/AgentTeam.Core/Services`; data-model.md `PullRequest.mergeCommit`, `PullRequest.mergedAt`, `PullRequestCheckStatus.lastProblem`
- [ ] T022 [US2] Tests, then code: the reports route, its limits and errors
- [ ] T023 [P] [US2] Tests in `tests/AgentTeam.Cli.Tests/PullRequests/GitHubReaderTests.cs`: the recorded answers of research.md, a draft, no status line, other statuses, broken text, time out, no `gh`; nothing printed by `gh` gets out
- [ ] T024 [US2] `src/AgentTeam.Cli/PullRequests/GitHubReader.cs`
- [ ] T025 [US2] Tests, then code: `PullRequestCheck.cs` and `team pr check`, exit codes and texts
- [ ] T026 [US2] E2E with a fake `gh`: quickstart.md 2 to 6

**Checkpoint**: one command brings the board up to date.

## Slice 3: the periodic check (US3)

**Independent test**: a merge made while nothing runs is recorded at the next start, with no turn and no message.

- [ ] T027 [P] [US3] Tests, then code: the switch, for the human's session only (REST, `team pr periodic`)
- [ ] T028 [US3] Tests in `tests/AgentTeam.Cli.Tests/PullRequests/PeriodicCheckTests.cs` on a controlled clock: at the start, every 5 minutes, once per PC, off, no open PR, a failure does not stop it
- [ ] T029 [US3] `src/AgentTeam.Cli/PullRequests/PeriodicCheck.cs` and `CheckTurn.cs`
- [ ] T030 [US3] Move the start of a runner out of `src/AgentTeam.Cli/Commands/RunnerCommands.cs` (no change of behaviour), then start the check there and in the console
- [ ] T031 [US3] Tests, then code: `team doctor` says whether `gh` is there and signed in, when the switch is on
- [ ] T032 [US3] E2E: quickstart.md 7 and 8

## Last

- [ ] T033 README: the feature, what the check needs, going back to an older version
- [ ] T034 The human follows "With GitHub" in quickstart.md

## Order

1a, then 1b, 2 and 3: each needs the one before. Inside a slice, `[P]` tasks touch different files. T007 and T017 wait for
T-59 and T-89, and the rest of their slices does not wait for them. The smallest release is 1a with 1b.
