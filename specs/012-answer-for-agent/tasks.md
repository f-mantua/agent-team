# Tasks: The human answers in an agent's place

**Input**: [plan.md](plan.md), [data-model.md](data-model.md), [contracts/answer-in-place.md](contracts/answer-in-place.md)

Tests come first and are seen failing before the code. `[P]`: can be done beside the others of its group. Stories: US1 list,
US2 answer, US3 recipient. The order is slice 1, 3, 2 (plan, "Slices").

## Slice 1: the server's rules

### Protocol and storage

- [x] T001 Write protocol 2.2 in `docs/protocol/v2.md` and `docs/protocol/message.schema.json`
- [x] T002 [P] Test: a 2.1 client reads a message with `inPlaceOf`; the envelope matches the schema, in `tests/AgentTeam.Server.Tests` and `tests/AgentTeam.Core.Tests`
- [x] T003 [P] Test: migration 0010 on a database with messages, and the 2.1 statements on the new one, in `tests/AgentTeam.Storage.Sqlite.Tests`
- [x] T004 `Message.inPlaceOf` (data-model.md) in `Models.cs`, `Dtos/Messages.cs`, `Mapping.cs`, `0010_answer_in_place.sql`, `SqliteMessageRepository.cs` and the in-memory store

### Answering (US2)

- [x] T005 [US2] Move today's rule and closing event for questions to the human from `MessagingService.cs` to `Services/AnswerRule.cs`, with the existing tests green
- [x] T006 [US2] Test: a permission keeps `leadQuestionId` after it is closed, and the leads' question is acknowledged once, in `tests/AgentTeam.Core.Tests`
- [x] T007 [US2] Keep `Permission.leadQuestionId` (data-model.md) in `PermissionService.cs`
- [x] T008 [US2] Tests: every row of "Who may answer a question between agents" (data-model.md), the asker as recipient, several recipients, a question asked by the human, an ordinary question in a thread named like a permission's
- [x] T009 [US2] Test on the SQLite store: human and recipient answer at the same moment, 100 times, one answer each time (SC-002)
- [x] T010 [US2] The rule, `inPlaceOf` on the answer and the `answer` detail of the refusal, in `AnswerRule.cs`
- [x] T011 [US2] Tests: each credential of the table in the contract, with origin and content type, in `tests/AgentTeam.Server.Tests`
- [x] T012 [US2] The right of the write link in `QuestionsEndpoints.cs` and `QuestionService.cs`
- [x] T013 [P] [US2] Tests, then text: `team answer`, `team send --type answer`, printed messages and MCP `answer` (`QuestionCommands.cs`, `Printer.cs`, `QuestionTools.cs`), and `inPlaceOf` in the asker's prompt (`Prompts.cs`)

### Listing (US1)

- [x] T014 [US1] Contract tests for both stores: each condition of "Listed questions" (data-model.md), the 7-day limit to the second, `olderHidden`, a permission request open and closed, two projects
- [x] T015 [US1] The queries in `Repositories/SqliteQuestionRepository.cs` and the in-memory store
- [x] T016 [US1] Tests: `GET /questions/open` with each link; `questions` is the same with and without questions between agents
- [x] T017 [US1] `betweenAgents` in `Dtos/Board.cs` and `WebBoardService.cs`
- [x] T018 [US1] Tests, then code: `question.closed` for the first answer and for expiry, once, not for permission requests, not for questions older than 7 days (`AnswerRule.cs`, `QuestionService.cs`)
- [x] T019 End to end: the recipient does not read its inbox, the human answers from the terminal, the asker goes on, a late answer is refused with the human's text
- [x] T020 README and `src/AgentTeam.Cli/Templates/TEAM.md`: what an agent does when its answer is refused

**Checkpoint**: from the terminal, one question has one answer.

## Slice 3: the recipient (US3)

- [x] T021 [US3] Tests: what an answer in place writes (data-model.md); recipient that read, did not read, acknowledged, left the team; runner never connected; the text with line breaks, quotes, markup and more than the limit
- [x] T022 [US3] `Services/AnswerInPlace.cs`: the acknowledgement and the notice, in the answer's write
- [x] T023 [US3] Tests: a notice does not end a wait, is not in a managed inbox, is returned once to an agent without a runner, is not counted as unread
- [x] T024 [US3] The reads in `MessagingService.cs` and the counts in `SqliteMessageRepository.cs`; `GET /messages/notices`
- [x] T025 [US3] Move the filter for permission answers from `RunnerLoop.cs` to `Runner/PermitAnswers.cs`, with the existing tests green
- [x] T026 [US3] Tests: the notice is in the next prompt; not alone; not lost after a failed or interrupted turn, a crash, or a restart of runner or server; a full prompt; a server without the endpoint; an endpoint that fails
- [x] T027 [US3] `Runner/TurnNotices.cs`, the block in `Prompts.cs`, two calls in `RunnerLoop.cs`
- [x] T028 [US3] End to end with the fake CLI: idle recipient, no turn after the answer (SC-003); the next turn has the notice (SC-004)

**Checkpoint**: the recipient is told, and no turn is spent on it.

## Slice 2: the board (US1, US2), after T-89 is merged

- [ ] T029 [US1] Browser tests: the section, the unchanged count and attention view, the line for older questions, the command without a write link, a question with markup
- [ ] T030 [US1] `agent-questions.js`; the loading of questions moves out of `board.js`
- [ ] T031 [US2] Browser tests: answer from a write link; answered by the recipient or expired while typing; focus and text after a refresh; a second page drops the question within 2 seconds (SC-005)
- [ ] T032 [US2] The controls of T-89 with the label, and "in place of" in the feed and the thread
- [ ] T033 Browser tests: 360 px, keyboard only, light and dark (FR-017)

## Before the release

- [ ] T034 By hand, by the tester: from a phone, find a waiting agent and answer within 30 seconds (SC-001)
- [ ] T035 By hand, by the tester: the previous server version on a copy of a real database
- [ ] T036 In the release notes: "For up to 60 minutes after the upgrade, a permission request that was closed just before it can still be listed as a question between agents. Answering it does not change the permission."

## Requirements and tasks

| Requirement | Tasks |
|---|---|
| FR-001 to FR-005 | T014 to T017, T029, T030 |
| FR-006 | T018, T031 |
| FR-007 to FR-010 | T008 to T013, T019 |
| FR-011 to FR-013 | T021 to T028 |
| FR-014, FR-015 | T011, T012 |
| FR-016, FR-017 | T029 to T033 |
