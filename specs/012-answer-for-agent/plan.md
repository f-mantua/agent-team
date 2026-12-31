# Implementation Plan: The human answers in an agent's place

**Branch**: `docs/t91-answer-for-agent-plan` (documents) | **Date**: 2026-12-31 | **Spec**: [spec.md](spec.md)

**Input**: the spec approved by the human on 2026-12-30. No code before the architect has reviewed this plan.

## Summary

One rule in the server's send path decides who may still answer a question between agents, so it holds for every surface.
The human's answer carries whom it replaces. In the same write, the question is acknowledged for its recipients and a
notice is stored for each of them. The runner adds waiting notices to the next prompt that starts for another reason.

## Technical Context

**Language/Version**: C# latest, .NET 11, nullable, warnings as errors; plain JavaScript modules for the board

**Primary Dependencies**: none new

**Storage**: SQLite, migration `0010_answer_in_place.sql`: one nullable column on `messages`. 0008 and 0009 belong to T-88

**Testing**: xUnit v3, `FakeTimeProvider`, `InMemoryTeamStore`, the store contract tests on both stores, Playwright for the board, the fake agent CLI for end to end

**Performance Goals**: an answered question leaves every open board within 2 seconds (SC-005)

**Constraints**: no turn for the recipient; the answer never waits for the recipient; no change for questions to the human

## Constitution Check

| Principle | How the plan meets it |
|---|---|
| I. Protocol-First | Protocol 2.2 is written in `docs/protocol/` before the code |
| II. One Core, thin adapters | Rule, list and notice are in Core. REST, MCP, CLI and board add nothing of their own |
| III. Agent-Agnostic | Claude, Codex and Copilot agents get the notice from the same runner code. An agent without a runner gets it when it reads its inbox |
| IV. TDD | In [tasks.md](tasks.md) each test task comes before its implementation |
| V. Local-First, YAGNI | One column. No new table, error code or permission kind |
| VI. Durability | Answer and notice are messages: stored in the same write, never deleted |
| VII. Human in Command | Only the human answers in place. The human's answer cannot be followed by a recipient's |
| VIII. Maintainability | See "Files that must not grow" |

No exception is needed.

## Design

Details: [data-model.md](data-model.md), [contracts/answer-in-place.md](contracts/answer-in-place.md). Choices and
alternatives: [research.md](research.md).

1. **The rule is in `MessagingService.InsertAsync`**, where every answer passes: `team answer`, `team send --type answer`, MCP, board and console. Checked only in `QuestionService`, `team send` would go around it. It runs inside the write, so of two simultaneous answers one is recorded.
2. **The server marks the answer**: `inPlaceOf` lists the recipients replaced. No request can set it.
3. **Permission requests are recognized by the stored request.** Today the server forgets the leads' question as soon as no lead can answer. It will keep that id: acknowledging twice already changes nothing.
4. **The question is acknowledged for its recipients**, as feature 010 does for leads. A runner already drops acknowledged messages before a turn, so nothing changes there.
5. **The notice is an `info` message that wakes nobody.** It is stored whether or not the recipient is connected.
6. **The runner asks for notices just before a turn** that already has messages, and acknowledges them when the turn ended well. They never enter its list of pending messages, so they cannot start, retry or extend a turn. After a crash they are still waiting on the server.

## Project Structure

```text
docs/protocol/                   v2.md, message.schema.json (2.2)
src/AgentTeam.Contracts/         Enums.cs (version), Dtos/Messages.cs, Dtos/Board.cs, Routes.cs
src/AgentTeam.Core/              Services/AnswerRule.cs (new: who may answer; takes over the rule for the human),
                                 Services/AnswerInPlace.cs (new: acknowledgement and notice),
                                 Services/{MessagingService,QuestionService,WebBoardService,PermissionService}.cs,
                                 Domain/Models.cs, Abstractions/IStore.cs
src/AgentTeam.Storage.Sqlite/    Migrations/0010_answer_in_place.sql, Repositories/SqliteQuestions.cs (new),
                                 Repositories/SqliteMessageRepository.cs
src/AgentTeam.Server/            Rest/QuestionsEndpoints.cs, Rest/MessagesEndpoints.cs,
                                 Board/wwwroot/agent-questions.js (new), questions.js, board.js, board.css
src/AgentTeam.Cli/               Runner/TurnNotices.cs (new), Runner/PermitAnswers.cs (moved out of the loop),
                                 Runner/Prompts.cs, Client/, Commands/QuestionCommands.cs, Output/Printer.cs
```

### Files that must not grow

| File | Lines on c1115f5 | How |
|---|---|---|
| `RunnerLoop.cs` | 1398 | The filter for permission answers moves to its own type first; the notices are two calls |
| `PermissionService.cs` | 545 | One line fewer: the id is no longer cleared |
| `board.js` | 550 | The new list is a module; the loading of questions moves into it |
| `TeamApiClient.cs` | 467 | The call for notices is in a type of its own, as `PullRequestClient` is |
| `InMemoryTeamStore.cs` | 495 | The question queries move to their own file |
| `StoreContractTests.cs` | 934 | The new contract tests are their own class |
| `MessagingService.cs` | 312 | Shrinks: the rule for the human moves to `AnswerRule` |

Measured again when each slice starts.

## Tests for older versions

1. **Older client**: the 2.1 form of a message, kept in the tests, reads an answer with `inPlaceOf` and a notice.
2. **Older runner, new server**: its turns do not change and it gets no notice. The notice waits; a late answer is refused with the human's answer.
3. **New runner, older server**: the notices endpoint does not exist. The turn runs without notices and nothing is reported as a failure.
4. **Older server on the new database**: the statements of 2.1 read and add messages.
5. **Older board page, new server**: the count and list of questions for the human are the same.

## Slices

| Slice | Content | Requirements | Needs | Size (estimate) |
|---|---|---|---|---|
| 1 | Protocol 2.2, the rule, `inPlaceOf`, closing events, the list in the API, right of the write link, text in CLI and MCP | FR-001 to FR-010, FR-014, FR-015 (server part) | T-88 for the numbers only | M |
| 3 | Acknowledgement, notice, runner | FR-011 to FR-013 | Slice 1 | S |
| 2 | The list and the controls on the board | FR-001, FR-004, FR-006, FR-016, FR-017 (page part) | Slice 1, T-89 | M |

T-59 is merged; T-89 is not in main `7de193d`. So the proposed order is 1, 3, 2. Slices 1 and 3 already work from the terminal.

**Base**: slice 1 uses migration 0010 and protocol 2.2 because T-88 uses 0008, 0009 and 2.1. Proposed: branch above
`feat/t88-merge-check`, or above main once T-88 is merged. If T-91 is to be merged first, the numbers change.

## Risks

- **First start after the upgrade**: a permission request closed by the older server has already lost the id of its leads' question. That question can be listed until it expires, at most 60 minutes. Answering it has no effect on the permission.
- **Told again after a failed or interrupted turn**: the notice is repeated then, like the turn's messages. "Once" in FR-012 means one turn that ended well.
- **The agent text inside a message from the human**: the notice quotes the question. It is cut, put on one line, placed last and named as the asker's words.
- **An answer given while the recipient's turn is starting**: between the runner's last check and the start there is a short moment in which the turn still starts. The recipient's answer is then refused. Same limit as today for any acknowledged message.
