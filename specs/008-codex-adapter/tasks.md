# Tasks: Codex runner adapter (008)

**Input**: spec.md, plan.md, research.md (R0 spike, R1–R8). Tests first (TDD). Owner: fe-dev.
**Base**: branch from `cabfe13` (008 docs on top of T-21 `1c1bbda`, which changes the runner's session handling).

## Phase 1: Contracts and setup

- [x] T001 Update `specs/005-agent-autostart/contracts/adapters.md` and `src/AgentTeam.Cli/Runner/Contracts.cs`: `ICliAdapter.SessionIdFromCli`, `ICliAdapter.SessionIdFrom(string stdoutLine)`, `TurnRequest.SessionId` may be empty when `CreateSession` and the CLI chooses the id (research R1); existing adapters return false/null
- [x] T002 [P] FakeCli Codex mode in `tests/AgentTeam.FakeCli/`: `exec --json` and `exec resume <id> --json` print the R0 event sequence (thread.started with a generated or resumed id, agent_message, command_execution, turn.completed), env knobs for failure/auth failure/slow turn as for the other modes; `--version` → `codex-cli 0.178.0`; `login status`; `resume <id>` interactive for attach
- [x] T003 Spike (real Codex, small prompts, scratch repo): MCP bearer token key (`bearer_token_env_var` or `http_headers`), passing a deny rules file with `--ignore-user-config`/`--ignore-rules`, SIGINT ends `codex exec` cleanly; record results in research.md R2/R4/R7 (human approved spending a little Codex subscription)
  - As built: the first-turn and resume events are recorded from Codex 0.178.0 (`Recorded/codex-*.jsonl`). `--ignore-user-config` still authenticates; there is **no per-run rules file option**, so `deny` is refused by `Validate` (R4). Auth failure = stderr "Not logged in", exit 1. SIGINT verified (R7): the turn ends without a result event, the thread stays resumable. MCP bearer not spiked (the agent uses the `team` shell CLI, not MCP, in the MVP; architect: can wait). Read-only has no network: `ask`/`readonly` are refused by validation (field `permissions`).

## Phase 2: US1 — run an agent on Codex with team up (P1)

- [x] T004 [P] [US1] Tests `tests/AgentTeam.Cli.Tests/Runner/CodexAdapterTests.cs`: BuildTurn first turn and resume (exact argument lists per R2, prompt with `<team-instructions>` from TEAM.md on the first turn only), BuildAttach, ParseVersion, Summarize (ok / failed / interrupted / auth), Describe lines (R5, hostile text escaped), SessionIdFrom(thread.started)
- [x] T005 [US1] `src/AgentTeam.Cli/Runner/Adapters/CodexAdapter.cs` + register in `Adapters.cs` (T004)
- [x] T006 [P] [US1] Tests then runner change in `src/AgentTeam.Cli/Runner/RunnerLoop.cs`: for `SessionIdFromCli` adapters, first turn without id, id recorded in state.json on the first `thread.started` line (sessionCreated true), resumes use it, a different reported id replaces it and logs `session_changed`; Claude/Copilot behaviour unchanged (T-21 tests stay green)
- [x] T007 [US1] `agents.json`: `reasoningEffort` (minimal|low|medium|high|xhigh, only for CLIs that support it; codex yes, others → invalid naming the field) in `src/AgentTeam.Cli/Runner/AgentsFile.cs` + tests; FR-012 cli change → new session (check existing logic covers a CLI-chosen id)
  - As built: `AgentsFile` accepts `cli: codex` and checks the effort's shape and that the CLI is codex; the allowed level list is checked by `CodexAdapter.Validate`. A CLI change starts a new session: `RunnerLoop` gives a CLI-choosing adapter an empty id until its first turn reports one.
- [x] T008 [US1] Adapter conformance tests include codex (`tests/AgentTeam.Cli.Tests/Runner/AdapterConformanceTests.cs`)
- [x] T009 [US1] Doctor: codex presence, min version 0.178.0, login (`codex login status`) with the same messages/exit codes (tests + implementation where the doctor code is CLI-specific)
  - As built: the doctor loops over `Adapters.All`, so presence and version need no new code (tests added). **No login check**: the other CLIs have none either; a missing login surfaces on the first turn as `authentication failed: run codex login`.
  - **Deferred (recorded after pr-reviewer's 008 review, architect OK'd the option)**: FR-009's `codex login status` check and the T011 "allow rules are ignored" doctor notice are NOT built. Both need a new probe (`ICliProbe` runs only `--version`) and a non-failing notice channel in `AgentCheck`/`Doctor.Format` (it only reports "can start"/"cannot start"). Until then: the first turn reports the missing login (stderr "Not logged in", exit 1 → `AuthFailed`: "authentication failed: run `codex login`", the runner stops asking and tells human), and the README says `allow` is ignored for Codex. Follow-up task T019 below.
- [x] T010 [US1] E2E `tests/AgentTeam.E2E.Tests/CodexRunnerScenarioTests.cs` with FakeCli: team up → message → turn → session recorded → second message resumes same id → team logs readable → stop
  - As built: `RunnerScenarioTests.Codex_first_turn_creates_its_own_session_and_the_next_message_resumes_it` (in-process runner like the other scenarios; stop is covered by the 005 scenarios).

## Phase 3: US2 — permission profiles (P1)

- [x] T011 [P] [US2] Tests: profile → sandbox/network/approval flags (research R3 table), trusted only with acceptRisk, deny rules mapping or validation refusal per T003 outcome, allow rules accepted with a doctor note
- [x] T012 [US2] Implement in `CodexAdapter.cs` / `AgentsFile.cs` validation (T011)

## Phase 4: US4 — attach, stop, interrupt, move an agent (P3)

- [x] T013 [US4] Tests + implementation: attach runs `codex resume <id>` interactive in the workdir with the same flags; stop/stop --now/restart/interrupt with the 005 rules (E2E with FakeCli)
  - As built: attach is `codex resume <id>` with the same sandbox flags (adapter and FakeCli tests). E2E `RunnerProcessScenarioTests.Codex_agent_stop_now_keeps_its_thread_and_restart_resumes_it` (real `team up`/`stop --now`/`restart` processes with the FakeCli codex persona): SIGINT sent, outcome Interrupted, the thread id kept, the restarted runner recovers the unacknowledged message and the next turn resume the same thread.
- [x] T014 [P] [US4] Docs: README/docs runner section — agents.json codex example (tester: fast coding model, medium effort; reviewer: most capable model, high effort), moving an agent from claude to codex (one edit + `team restart`, new session), level 1 refuses instead of asking, network on for `edits`

**Checkpoint**: MVP — tester and pr-reviewer can move into agents.json with `"cli": "codex"`.

## Phase 5: US3 — level 2 approvals via app-server (P2, after MVP)

- [ ] T015 Spike `codex app-server` (JSON-RPC, approval requests), go/no-go recorded in research.md R8
- [ ] T016 If go: tasks added here by the architect (permit-style questions, fallback to level 1, mode in doctor/runners)

## Follow-up: option 3, MCP for Codex (after Phase 4)

- [ ] T018 Codex agents talk to the team over MCP instead of the `team` shell CLI (`join` first, then the MCP tools), so a read-only sandbox works: then `ask`/`readonly` stop being refused by validation (field `permissions`, `CodexAdapter.Validate`). Needs: how Codex gets the project MCP server for a run (`-c mcp_servers.…` flags, no user config), the MCP bearer/identity question left open in T003 (identity comes from `join`; a re-join with the same name/role only adds a session), a Codex-specific prompt (join first; no "file-viewing tool, not the shell" rule), tests with FakeCli, doctor/README update. Architect decision, 2026-12-18.

- [ ] T019 `team doctor` / `team up` for Codex: login check (`codex login status`, exit 0 = logged in, through a probe next to `ReadVersionAsync`) with the same message style as a missing CLI, and a notice (not a failure) per agent whose `allow` is ignored. Deferred from T009/T011 (pr-reviewer, 008 review).

## Polish

- [ ] T017 `./scripts/check.sh --browser` green; quickstart walkthrough with a real Codex agent (human)
