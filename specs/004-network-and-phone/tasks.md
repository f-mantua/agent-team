# Tasks — Network and phone

For every pair observe failing tests first, implement minimally, refactor and rerun. Include all affected REST and MCP input/output contracts and E2E scenarios. Paths relative to repository root. [P] permits concurrent work in distinct files.

## Phase 1: Setup

- [x] T001 Specify protocol v2, coordinated cutover, grants and errors in docs/protocol/v2.md against contracts/network.md.
- [x] T002 [P] Document backup, offline recovery and Compose validation fixtures in specs/004-network-and-phone/quickstart.md with actual CLI config commands.

## Phase 2: Foundational

- [x] T003 Add failing serialization, assignment expectedVersion and route tests plus upgrade tests from 009 migration 0005 in tests/AgentTeam.Server.Tests/NetworkContractsTests.cs and tests/AgentTeam.Storage.Sqlite.Tests/NetworkMigrationTests.cs.
- [x] T004 Define v2 DTOs and tools in src/AgentTeam.Contracts/Routes.cs and src/AgentTeam.Contracts/Network.cs, extend AssignTaskRequest in src/AgentTeam.Contracts/Dtos/Tasks.cs and add the migration in src/AgentTeam.Storage.Sqlite/Migrations/0006_network.sql covering data-model.md Invitation.binding, Invitation.expiresAt, Invitation.usedAt, Session.scope, Session.id, Session.revokedAt, Token.hash and Token.expiresAt. Stage v2 separately from active v1 constants. Commit contracts before component work.

## Phase 3: US3 — Admission (P3)

Goal and checkpoint: provision privately, race 20 joins, resume only with valid credentials and preserve runner startup.

- [x] T005 [P] [US3] Test admin bootstrap, invitation mismatch, races, recovery, resume and v1 denial across REST/MCP in tests/AgentTeam.Server.Tests/AdmissionTests.cs.
- [x] T006 [P] [US3] Test isolated init, CLI, MCP, agent restrictions, upgrade and runner enrollment in tests/AgentTeam.E2E.Tests/EnrollmentTests.cs.
- [ ] T007 [P] [US3] Test changed repository origins, scheme, port, overrides, redirects, legacy bindings and same-ID collisions with zero secrets reaching a second server in tests/AgentTeam.Cli.Tests/OriginTests.cs. Cover managed IDs without config or listing and ambiguous names. *(open: redirects and ambiguous names have no test yet; the rest is covered, legacy bindings in LegacyCredentialTests.cs)*
- [x] T008 [P] [US3] Test board first load, project switch, streams and answers against v2 alone in tests/AgentTeam.Board.Tests/CutoverTests.cs. Assert comment GET works with read, POST fails with read or answer (including legacy links), and no composer appears.
- [x] T009 [US3] Implement admin bootstrap and atomic enrollment in src/AgentTeam.Core/Admission.cs and src/AgentTeam.Storage.Sqlite/Repositories/AdmissionRepository.cs per data-model.md Invitation.binding, Invitation.expiresAt, Invitation.usedAt, Session.scope and Token.hash.
- [x] T010 [US3] Pin data-model.md Credential.origin in src/AgentTeam.Cli/Config/{CredentialStore,KnownProjects}.cs and enforce before sending in src/AgentTeam.Cli/Client/ and src/AgentTeam.Cli/Commands/CommandContext.cs. Resolve managed IDs and names locally without anonymous listing or human fallback.
- [x] T011 [US3] Migrate CLI, runner and MCP clients to v2, including secure admin file handling, invite, recovery, authenticated join and runner handoff in src/AgentTeam.Cli/Commands/, src/AgentTeam.Runner/ and src/AgentTeam.Cli/Templates/.
- [x] T012 [US3] Migrate initial and switched board bases in src/AgentTeam.Server/Board/wwwroot/api.js. Hide the comment form in src/AgentTeam.Server/Board/wwwroot/detail.js and remove read permission on POST in src/AgentTeam.Server/Rest/CommentEndpoints.cs.
- [x] T013 [US3] After both client migrations, activate v2 and retire v1 in src/AgentTeam.Contracts/Routes.cs and src/AgentTeam.Server/ServerHost.cs. Enforce project and join guards and wire invitations in src/AgentTeam.Server/Rest/{Projects,Agents}Endpoints.cs and src/AgentTeam.Server/Mcp/. Gate cutover on managed worktree and board regression tests.

## Phase 4: US4 — Session controls (P4)

Goal and checkpoint: saturation and invalidation affect only the targeted actor or session (SC-004).

- [x] T014 [P] [US4] Test clock boundaries, concurrent quotas and lease cleanup in tests/AgentTeam.Core.Tests/SessionPolicyTests.cs.
- [x] T015 [P] [US4] Test CLI/REST/MCP rotation, recovery, restart, grouped revocation, redaction and live disconnects in tests/AgentTeam.Server.Tests/SessionsTests.cs and tests/AgentTeam.E2E.Tests/SessionsTests.cs.
- [x] T016 [US4] Implement lifecycle, cancellation and quotas in src/AgentTeam.Core/SessionPolicy.cs and src/AgentTeam.Storage.Sqlite/Repositories/SessionRepository.cs per data-model.md Session.id, Session.scope, Session.revokedAt, Token.hash, Token.expiresAt and Quota.key.
- [x] T017 [US4] Wire guards, retry responses, list, revoke and renewal through src/AgentTeam.Server/Auth/, src/AgentTeam.Server/Rest/, src/AgentTeam.Server/Mcp/ and src/AgentTeam.Cli/Commands/.

## Phase 5: US1 — Phone MVP (P1)

Goal and checkpoint: scan and answer on both portrait widths (SC-001) with all network gates active.

- [x] T018 [P] [US1] Test real TLS, unsafe bind refusal, Host/Origin checks, shutdown, Compose defaults and QR decoding in tests/AgentTeam.E2E.Tests/NetworkTests.cs.
- [x] T019 [P] [US1] Test six views, navigation, stale state, link replacement and permission races in tests/AgentTeam.Board.Tests/PhoneTests.cs.
- [ ] T020 [P] [US1] Test fresh and upgraded Compose volumes, custom host port, TLS health, loopback-only publishing, private admin import, init, restart and certificate mismatch in tests/AgentTeam.Distribution.Tests/ComposeTests.cs. *(open: live Docker runs; ComposeTests.cs checks the files only, UpgradeTests.cs and ResetHumanTests.cs cover upgrade and import without Docker)*
- [x] T021 [US1] Implement explicit TLS listener and origin restrictions in src/AgentTeam.Server/ServerHost.cs, src/AgentTeam.Server/Security/ and src/AgentTeam.Cli/Commands/.
- [x] T022 [US1] Configure Dockerfile and compose.yaml for local TLS, health and isolated publishing. Implement offline certificate bootstrap in src/AgentTeam.Server/Security/ and private import per data-model.md Credential.origin in src/AgentTeam.Cli/Commands/AdminCommand.cs.
- [x] T023 [US1] Generate scoped QR locally and display expiry in src/AgentTeam.Cli/Commands/ and src/AgentTeam.Cli/AgentTeam.Cli.csproj.
- [x] T024 [P] [US1] Adapt portrait layouts, touch navigation, reconnect and question controls in src/AgentTeam.Server/Board/wwwroot/{board.css,board.js,sse.js,questions.js}.

## Phase 6: US2 — Board writes (P2)

Goal and checkpoint: verify independently scoped writes, conflicts and priority delivery with two viewers (SC-002).

- [x] T025 [P] [US2] Test issuance, CLI denial, write-only comment POST, missing assignment version (400), concurrent reassignments (one 409, no extra history/event), scope matrix, revocation and human attribution in tests/AgentTeam.Server.Tests/BoardWriteTests.cs and tests/AgentTeam.Cli.Tests/BoardWriteTests.cs.
- [x] T026 [P] [US2] Test create, assign, move, write-only comment form, stale reassignment refresh without replay, escaped previews, cancellation, double taps and delivery in tests/AgentTeam.Board.Tests/WriteTests.cs.
- [x] T027 [US2] Add write issuance and allowlist per data-model.md Session.scope and Token.expiresAt in src/AgentTeam.Core/BoardAccess.cs, src/AgentTeam.Server/Rest/{Board,Tasks,Messages,Comment}Endpoints.cs and src/AgentTeam.Cli/Commands/.
- [x] T028 [US2] Require expectedVersion for board assignments in src/AgentTeam.Server/Rest/TasksEndpoints.cs and enforce atomic comparison in src/AgentTeam.Core/Services/TaskService.cs and src/AgentTeam.Storage.Sqlite/Repositories/SqliteTaskRepository.cs.
- [x] T029 [US2] Implement isolated tab grants, assignment and move with displayed expectedVersion, write-authorized comments, confirmation and error states in src/AgentTeam.Server/Board/wwwroot/{api.js,board.js,kanban.js,detail.js}.

## Phase 7: Polish & Cross-Cutting Concerns

- [x] T030 Update SECURITY.md and README.md with migration, private QR handling, trusted HTTPS and Tailscale setup, renewal and residual OS trust.
- [ ] T031 Run specs/004-network-and-phone/quickstart.md, verify single-file packaging and full AgentTeam.slnx build/tests. Record SC-001–004 evidence and review constitution I–VII before merge. *(open: physical phone and live Docker checks, see quickstart.md)*

## Dependencies & Execution Order

Setup → contracts → US3 → US4 → US1 → US2 → polish. Keep external binding disabled until US3 and US4 pass. Each checkpoint uses its own fixtures.

## Parallel Examples

After contracts, pair T005/T006 for US3, T014/T015 for US4, T018/T019 for US1 and T025/T026 for US2 at their respective phase starts. After T021 split T023/T024.

## Implementation Strategy

Validate each phase independently. Stop at US1 for a secure phone pilot. Enable optional writes only after the US2 scope matrix passes.
