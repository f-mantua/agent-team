# Tasks — Network and phone

For every pair observe failing tests first, implement minimally, refactor and rerun. Include all affected REST and MCP input/output contracts and E2E scenarios. Paths relative to repository root. [P] permits concurrent work in distinct files.

## Phase 1: Setup

- [ ] T001 Specify protocol v2, coordinated cutover, grants and errors in docs/protocol/v2.md against contracts/network.md.
- [ ] T002 [P] Document backup, offline recovery and Compose validation fixtures in specs/004-network-and-phone/quickstart.md with actual CLI config commands.

## Phase 2: Foundational

- [ ] T003 Add failing serialization, route and upgrade tests in tests/AgentTeam.Server.Tests/NetworkContractsTests.cs and tests/AgentTeam.Storage.Sqlite.Tests/NetworkMigrationTests.cs.
- [ ] T004 Define v2 DTOs and tools in src/AgentTeam.Contracts/Routes.cs and src/AgentTeam.Contracts/Network.cs and migration in src/AgentTeam.Storage.Sqlite/Migrations/0005_network.sql covering data-model.md Invitation.binding, Invitation.expiresAt, Invitation.usedAt, Session.scope, Session.id, Session.revokedAt, Token.hash and Token.expiresAt. Commit contracts before component work.

## Phase 3: US3 — Admission (P3)

Goal and checkpoint: provision privately, race 20 joins, resume only with valid credentials and preserve runner startup.

- [ ] T005 [P] [US3] Test admin bootstrap, invitation mismatch, races, recovery, resume and v1 denial across REST/MCP in tests/AgentTeam.Server.Tests/AdmissionTests.cs.
- [ ] T006 [P] [US3] Test isolated init, CLI, MCP, agent restrictions, upgrade and runner enrollment in tests/AgentTeam.E2E.Tests/EnrollmentTests.cs.
- [ ] T007 [US3] Implement admin bootstrap and atomic enrollment in src/AgentTeam.Core/Admission.cs and src/AgentTeam.Storage.Sqlite/Repositories/AdmissionRepository.cs per data-model.md Invitation.binding, Invitation.expiresAt, Invitation.usedAt, Session.scope and Token.hash.
- [ ] T008 [US3] Enforce project and join guards, disable legacy routes and wire invitations in src/AgentTeam.Server/Rest/ProjectsEndpoints.cs, src/AgentTeam.Server/Rest/AgentsEndpoints.cs and src/AgentTeam.Server/Mcp/.
- [ ] T009 [US3] Add secure admin file handling, invite, recovery, authenticated join and runner handoff in src/AgentTeam.Cli/Commands/, src/AgentTeam.Runner/ and src/AgentTeam.Cli/Templates/.

## Phase 4: US4 — Session controls (P4)

Goal and checkpoint: saturation and invalidation affect only the targeted actor or session (SC-004).

- [ ] T010 [P] [US4] Test clock boundaries, concurrent quotas and lease cleanup in tests/AgentTeam.Core.Tests/SessionPolicyTests.cs.
- [ ] T011 [P] [US4] Test CLI/REST/MCP rotation, recovery, restart, grouped revocation, redaction and live disconnects in tests/AgentTeam.Server.Tests/SessionsTests.cs and tests/AgentTeam.E2E.Tests/SessionsTests.cs.
- [ ] T012 [US4] Implement lifecycle, cancellation and quotas in src/AgentTeam.Core/SessionPolicy.cs and src/AgentTeam.Storage.Sqlite/Repositories/SessionRepository.cs per data-model.md Session.id, Session.scope, Session.revokedAt, Token.hash, Token.expiresAt and Quota.key.
- [ ] T013 [US4] Wire guards, retry responses, list, revoke and renewal through src/AgentTeam.Server/Auth/, src/AgentTeam.Server/Rest/, src/AgentTeam.Server/Mcp/ and src/AgentTeam.Cli/Commands/.

## Phase 5: US1 — Phone MVP (P1)

Goal and checkpoint: scan and answer on both portrait widths (SC-001) with all network gates active.

- [ ] T014 [P] [US1] Test real TLS, unsafe bind refusal, Host/Origin checks, shutdown, Compose defaults and QR decoding in tests/AgentTeam.E2E.Tests/NetworkTests.cs.
- [ ] T015 [P] [US1] Test six views, navigation, stale state, link replacement and permission races in tests/AgentTeam.Board.Tests/PhoneTests.cs.
- [ ] T016 [US1] Implement explicit TLS listener and origin restrictions in src/AgentTeam.Server/ServerHost.cs, src/AgentTeam.Server/Security/ and src/AgentTeam.Cli/Commands/.
- [ ] T017 [US1] Generate scoped QR locally and display expiry in src/AgentTeam.Cli/Commands/ and src/AgentTeam.Cli/AgentTeam.Cli.csproj.
- [ ] T018 [P] [US1] Adapt portrait layouts, touch navigation, reconnect and question controls in src/AgentTeam.Server/Board/wwwroot/{board.css,board.js,sse.js,questions.js}.

## Phase 6: US2 — Board writes (P2)

Goal and checkpoint: verify independently scoped writes, conflicts and priority delivery with two viewers (SC-002).

- [ ] T019 [P] [US2] Test issuance, CLI denial, scope matrix, revocation and human attribution in tests/AgentTeam.Server.Tests/BoardWriteTests.cs and tests/AgentTeam.Cli.Tests/BoardWriteTests.cs.
- [ ] T020 [P] [US2] Test create, assign, move, stale edits, escaped previews, cancellation, double taps and delivery in tests/AgentTeam.Board.Tests/WriteTests.cs.
- [ ] T021 [US2] Add write issuance and allowlist per data-model.md Session.scope and Token.expiresAt in src/AgentTeam.Core/BoardAccess.cs, src/AgentTeam.Server/Rest/{Board,Tasks,Messages}Endpoints.cs and src/AgentTeam.Cli/Commands/.
- [ ] T022 [US2] Implement isolated tab grants, task controls, confirmation and error states in src/AgentTeam.Server/Board/wwwroot/{api.js,board.js,kanban.js,detail.js}.

## Phase 7: Polish & Cross-Cutting Concerns

- [ ] T023 Update SECURITY.md and README.md with migration, private QR handling, trusted HTTPS and Tailscale setup, renewal and residual OS trust.
- [ ] T024 Run specs/004-network-and-phone/quickstart.md, verify single-file packaging and full AgentTeam.slnx build/tests. Record SC-001–004 evidence and review constitution I–VII before merge.

## Dependencies & Execution Order

Setup → contracts → US3 → US4 → US1 → US2 → polish. Keep external binding disabled until US3 and US4 pass. Each checkpoint uses its own fixtures.

## Parallel Examples

After contracts, pair T005/T006 for US3, T010/T011 for US4, T014/T015 for US1 and T019/T020 for US2 at their respective phase starts. After T016 split T017/T018.

## Implementation Strategy

Validate each phase independently. Stop at US1 for a secure phone pilot. Enable optional writes only after the US2 scope matrix passes.
