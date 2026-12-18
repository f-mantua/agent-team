# Tasks: Codex runner adapter (008)

**Input**: spec.md, plan.md, research.md (R0 spike, R1–R8). Tests first (TDD). Owner: fe-dev.
**Base**: branch from `cabfe13` (008 docs on top of T-21 `1c1bbda`, which changes the runner's session handling).

## Phase 1: Contracts and setup

- [ ] T001 Update `specs/005-agent-autostart/contracts/adapters.md` and `src/AgentTeam.Cli/Runner/Contracts.cs`: `ICliAdapter.SessionIdFromCli`, `ICliAdapter.SessionIdFrom(string stdoutLine)`, `TurnRequest.SessionId` may be empty when `CreateSession` and the CLI chooses the id (research R1); existing adapters return false/null
- [ ] T002 [P] FakeCli Codex mode in `tests/AgentTeam.FakeCli/`: `exec --json` and `exec resume <id> --json` print the R0 event sequence (thread.started with a generated or resumed id, agent_message, command_execution, turn.completed), env knobs for failure/auth failure/slow turn as for the other modes; `--version` → `codex-cli 0.178.0`; `login status`; `resume <id>` interactive for attach
- [ ] T003 Spike (real Codex, small prompts, scratch repo): MCP bearer token key (`bearer_token_env_var` or `http_headers`), passing a deny rules file with `--ignore-user-config`/`--ignore-rules`, SIGINT ends `codex exec` cleanly; record results in research.md R2/R4/R7 (human approved spending a little Codex subscription)

## Phase 2: US1 — run an agent on Codex with team up (P1)

- [ ] T004 [P] [US1] Tests `tests/AgentTeam.Cli.Tests/Runner/CodexAdapterTests.cs`: BuildTurn first turn and resume (exact argument lists per R2, prompt with `<team-instructions>` from TEAM.md on the first turn only), BuildAttach, ParseVersion, Summarize (ok / failed / interrupted / auth), Describe lines (R5, hostile text escaped), SessionIdFrom(thread.started)
- [ ] T005 [US1] `src/AgentTeam.Cli/Runner/Adapters/CodexAdapter.cs` + register in `Adapters.cs` (T004)
- [ ] T006 [P] [US1] Tests then runner change in `src/AgentTeam.Cli/Runner/RunnerLoop.cs`: for `SessionIdFromCli` adapters, first turn without id, id recorded in state.json on the first `thread.started` line (sessionCreated true), resumes use it, a different reported id replaces it and logs `session_changed`; Claude/Copilot behaviour unchanged (T-21 tests stay green)
- [ ] T007 [US1] `agents.json`: `reasoningEffort` (minimal|low|medium|high|xhigh, only for CLIs that support it; codex yes, others → invalid naming the field) in `src/AgentTeam.Cli/Runner/AgentsFile.cs` + tests; FR-012 cli change → new session (check existing logic covers a CLI-chosen id)
- [ ] T008 [US1] Adapter conformance tests include codex (`tests/AgentTeam.Cli.Tests/Runner/AdapterConformanceTests.cs`)
- [ ] T009 [US1] Doctor: codex presence, min version 0.178.0, login (`codex login status`) with the same messages/exit codes (tests + implementation where the doctor code is CLI-specific)
- [ ] T010 [US1] E2E `tests/AgentTeam.E2E.Tests/CodexRunnerScenarioTests.cs` with FakeCli: team up → message → turn → session recorded → second message resumes same id → team logs readable → stop

## Phase 3: US2 — permission profiles (P1)

- [ ] T011 [P] [US2] Tests: profile → sandbox/network/approval flags (research R3 table), trusted only with acceptRisk, deny rules mapping or validation refusal per T003 outcome, allow rules accepted with a doctor note
- [ ] T012 [US2] Implement in `CodexAdapter.cs` / `AgentsFile.cs` validation (T011)

## Phase 4: US4 — attach, stop, interrupt, move an agent (P3)

- [ ] T013 [US4] Tests + implementation: attach runs `codex resume <id>` interactive in the workdir with the same flags; stop/stop --now/restart/interrupt with the 005 rules (E2E with FakeCli)
- [ ] T014 [P] [US4] Docs: README/docs runner section — agents.json codex example (tester: fast coding model, medium effort; reviewer: most capable model, high effort), moving an agent from claude to codex (one edit + `team restart`, new session), level 1 refuses instead of asking, network on for `edits`

**Checkpoint**: MVP — tester and pr-reviewer can move into agents.json with `"cli": "codex"`.

## Phase 5: US3 — level 2 approvals via app-server (P2, after MVP)

- [ ] T015 Spike `codex app-server` (JSON-RPC, approval requests), go/no-go recorded in research.md R8
- [ ] T016 If go: tasks added here by the architect (permit-style questions, fallback to level 1, mode in doctor/runners)

## Polish

- [ ] T017 `./scripts/check.sh --browser` green; quickstart walkthrough with a real Codex agent (human)
