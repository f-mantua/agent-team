# Tasks: Runner usage and cost management

Paths below use `src/AgentTeam.` before project names and `tests/AgentTeam.` for tests. Each red task must fail for the intended reason before its implementation. Refactor only on green.

## Phase 1: Setup

- [x] T001 Document [interfaces](contracts/usage.md), capability negotiation and delivery rules in docs/protocol/v1.md before code.

## Phase 2: Foundations

- [x] T002 Red serialization, upgrade from 0004 to 0005, idempotent reopen of 0005, project isolation and uniqueness tests in Server.Tests/UsageContractTests.cs and Storage.Sqlite.Tests/UsageMigrationTests.cs.
- [x] T003 Commit Contracts/Dtos/Usage.cs, messaging DTO changes and Storage.Sqlite/Migrations/0005_usage.sql against all [data-model.md](data-model.md) rows before splitting work. Reserve 0006 for feature 004. At integration test both 0004 → 0006 and 0005 → 0006 for preserved data and one application per version in Storage.Sqlite.Tests/UsageMigrationTests.cs.

## Phase 3: US1 Usage visibility (P1 MVP)

Prove both views reconcile a mixed ten-turn sample including duplicate settlement.

- [x] T004 [P] [US1] Red normalization, outage, delayed duplicate finish across UTC midnight (day, hour and trailing counts), crash recovery and baseline cases in Cli.Tests/UsageTests.cs and Core.Tests/UsageTests.cs.
- [x] T005 [P] [US1] Red start and finish REST contracts plus usage REST and MCP contracts including access checks in Server.Tests/UsageContractTests.cs and mixed board scenario in E2E.Tests/RunnerUsageTests.cs.
- [x] T006 [US1] Implement atomic admission, settlement and rollups in Core/Services/UsageService.cs and Storage.Sqlite/Repositories/SqliteUsageRepository.cs per data-model.md Attempt.id, Attempt.state, Attempt.completedAt, Attempt.tokens, Attempt.usd, Session.highWater and Session.context.
- [x] T007 [US1] Map Server/Rest/UsageEndpoints.cs and Server/Mcp/UsageTools.cs, register in Server/ServerHost.cs and implement Cli/Runner/Adapters event extraction and RunnerLoop.cs durable timestamp capture and receipt replay.
- [x] T008 [US1] Display snapshots and offline gaps in Cli/Commands/RunnerCommands.cs and Server/Board/wwwroot/agents.js.

## Phase 4: US2 Shared recovery (P1)

Prove only affected runners defer, survive restart and resume within 60 seconds.

- [x] T009 [P] [US2] Red time parsing, DST, quoted text and ordinary errors in Cli.Tests/ClaudeLimitTests.cs.
- [x] T010 [P] [US2] Red human-only DELETE, agent and board denial and MCP tool absence in Server.Tests/UsageContractTests.cs and lost start response → sibling hold → same-ID retry (zero launches, one after release), shared reset, stop and ack races in E2E.Tests/RunnerUsageTests.cs.
- [x] T011 [US2] Implement data-model.md Hold.release, notice, pre-launch hold recheck on every admission replay and human-only clearance in Core/Services/UsageService.cs, Storage.Sqlite/Repositories/SqliteUsageRepository.cs and Server/Rest/UsageEndpoints.cs.
- [x] T012 [US2] Classify provider failure in Cli/Runner/Adapters/ClaudeAdapter.cs, require fresh admission before spawn and defer/recover in Cli/Runner/RunnerLoop.cs and confirm manual clearance in Cli/Commands/RunnerCommands.cs.

## Phase 5: US3 Budgets (P2)

Prove an overshoot pauses once and overlapping windows release independently.

- [x] T013 [P] [US3] Red unsupported and missing metrics, UTC boundaries and concurrent holds in Core.Tests/BudgetTests.cs.
- [x] T014 [P] [US3] Red human policy PUT, agent denial, stale revision and inline override in Server.Tests/UsageContractTests.cs. Test raised/removed caps, edits after approval, restart, daily cost, hourly tokens and notice count in E2E.Tests/RunnerUsageTests.cs.
- [x] T015 [US3] Load data-model.md Policy.caps in Cli/Runner/AgentsFile.cs. Bind approval in Cli/Runner/WiderPermissions.cs, Cli/Console/Palette.cs and Cli/Commands/RunnerCommands.cs. Persist human grants via Server/Rest/UsageEndpoints.cs and Storage.Sqlite/Repositories/SqliteUsageRepository.cs. Enforce server policy before admission and notify on settlement in Core/Services/UsageService.cs. Show holds via Runner/RunnerModels.cs.

## Phase 6: US4 Session rotation (P2)

Prove ten idle rotations preserve pending IDs, permissions and usage.

- [x] T016 [P] [US4] Red busy, attach lock, unknown context, unapproved rotation edits/removal, stale fingerprints and agent refusal in Cli.Tests/SessionRotationTests.cs.
- [x] T017 [P] [US4] Red manual and threshold identity changes including Codex first turn in E2E.Tests/RunnerUsageTests.cs.
- [x] T018 [US4] Validate data-model.md Policy.rotateAbove in Core/Services/UsageService.cs and extend 006 approval checks in Cli/Runner/WiderPermissions.cs and Cli/Console/Palette.cs. Wire Cli/Runner/AgentsFile.cs, Cli/Commands/RunnerCommands.cs, Cli/Runner/RunnerLoop.cs and Cli/Runner/Prompts.cs for safe rotation and task references.

## Phase 7: US5 Quiet updates (P3)

Prove 500 quiet deliveries stay readable and never delay a directive.

- [x] T019 [P] [US5] Red send, wait and inbox contract tests for REST/MCP, invalid types and old peers in Server.Tests/QuietMessageTests.cs.
- [x] T020 [P] [US5] Red restart, backlog, manual wait and directive scenario in E2E.Tests/RunnerUsageTests.cs.
- [x] T021 [US5] Implement data-model.md Delivery.noWake in Core/Services/MessagingService.cs and Storage.Sqlite/Repositories with pre-page filtering. Wire Server/Rest, Server/Mcp/MessagingTools.cs, Cli/Commands and Cli/Runner/RunnerLoop.cs.

## Phase 8: Polish

- [x] T022 Update README.md and managed runner instructions in Cli with limits, estimates, pause recovery and opt-in behavior.
- [x] T023 Run [quickstart.md](quickstart.md), verify SC-001–004 and require green AgentTeam.slnx build and tests before merge.

## Dependencies & Execution Order

T001 → T002 → T003 → US1 → US2 → US3. US4 needs US3 for policy approval. US5 needs T003 only. Merge shared runner and E2E edits sequentially, then T022–T023.

## Parallel examples

Run red pairs on separate files after contracts land. US1 T004/T005, US2 T009/T010, US3 T013/T014, US4 T016/T017, US5 T019/T020.

## Implementation Strategy

Ship US1 as the measurement MVP. Validate each subsequent story independently in priority order. Keep new policies off until configured.

## Validation

On 2026-12-22, `./scripts/check.sh` on 77baa26 passed 2,278 tests with 105 skips (browser and optional distribution checks). The session-lock and threshold theory also passed ten consecutive runs. The quickstart scenarios are covered across the Core, server, CLI and E2E fixtures. No live provider credentials were used.
