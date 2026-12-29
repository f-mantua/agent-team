# Tasks: Permission delegation and autopilot

**Input**: [spec.md](spec.md), [plan.md](plan.md), [data-model.md](data-model.md), [contracts/](contracts/)

Every test task is seen failing before the task after it starts. `[P]`: can run in parallel.

## Slice 1: server side (US1, US2, US3)

- [x] T001 Contracts: `Dtos/Permissions.cs`, routes, tool names, event kinds, `permission_not_found`
- [x] T002 Protocol: permission requests in `docs/protocol/v2.md`, answer access extended to them
- [x] T003 [US1] Tests: `PermissionServiceTests`: routes, authority, reason required, lead limit, no available lead, the lead's own request
- [x] T004 [US2] Tests: an escalated request ignores the lead, names its category, and is decided by the question to `human`
- [x] T005 [US3] Tests: undo window, block, too late, human first, no poll, another server run, block and end at once
- [x] T006 [P] Tests: repository contract for both stores, migration 0007
- [x] T007 `Permission`, `IPermissionRepository`, both stores, migration
- [x] T008 `PermissionService`; `YesAnswer` shared with `team permit`
- [x] T009 Tests: REST contract (codes, visibility, answer token) and MCP tools
- [x] T010 `PermissionsEndpoints`, `PermissionTools`, `PermissionSweep`

**Checkpoint**: a request can be created, answered, blocked and read through REST and MCP.

## Slice 2: runner side (US1, US2)

- [x] T011 Check research R8.1–R8.3 with the real CLIs; record the results in `research.md`
- [x] T012 [P] Tests: `delegation` in `agents.json`: fields, ranges, unknown names, Codex refused
- [x] T013 `AgentsFile` and `AgentSpec`
- [x] T014 [P] Tests: `WiderPermissions` for each change that gives more freedom
- [x] T015 `WiderPermissions`, `GrantedPermissions`, fingerprint
- [x] T016 [US2] Tests: table of at least 10 actions per category, joined and unclear commands included (SC-002)
- [x] T017 [US2] `ShellReader`, `Classifier`
- [x] T018 [US1] Tests: `team permit` with delegation on (allow, deny, blocked, server down) and off (unchanged)
- [x] T019 [US1] `PermitDecision`, `CopilotHook` (the `write` rule gives way), `ClaudeAdapter` mode and time limits
- [x] T019a Tests, then code: in the question to the human the request cannot imitate the words around it, as in the leads'
  question since slice 1. Both writers: `PermitDecision` (005) and `PermissionService.AskHumanAsync`. Update
  `specs/005-agent-autostart/contracts/permit.md` and `contracts/permissions-api.md`, and check what the console's "For you" box
  leaves out of the text
- [x] T019b Settled in slice 1: only `route` is strict (architect: the other enums of the API do not change). Before: consider
  `allowIntegerValues: false` in `TeamJson`: `route: 0` meant `lead`. It affects every enum of the API, so
  first check what clients and stored data send as numbers; then tests and code, and the protocol text if it changes
- [x] T020 Tests, then code: the turn clock pauses while the request is open; `permission (lead)` in `team runners`
- [x] T021 Tests, then code: `team permission list|approve|deny|escalate|block`
- [x] T022 `TEAM.md` template: text for leads
- [x] T023 E2E: lead approves, denies, escalates; push reaches the human
- [x] T023a After the rebase onto the main with T-41: `ProjectView.Wrapper` (console, "For you" box) strips the old words around
  the request; follow `PermissionQuestion.Body`, tests first
- [x] T023b Review of the slice: the classifier lists what is safe (options, sed and awk programs, shell forms), looks at commands
  inside commands, and protects `CLAUDE.md`, `AGENTS.md` and `.github/copilot-instructions.md`

**Checkpoint**: delegation can be turned on; the human blocks with `team permission block`.

## Slice 3: human side (US3)

- [x] T024 Tests, then code: console: open windows with time left and a block key, after the questions for the human
- [ ] T025 Tests, then code: board: the same list, block with the answer access, also at phone size
- [ ] T026 Tests, then code: lead answers and blocks in the feed of console (done) and board
- [ ] T027 E2E: a block within the window, from console (done) and board

## Slice 4: autopilot (US4)

- [ ] T028 Check research R8.2 for edits; record the result
- [ ] T029 Tests: scope table (worktree, links, `..`, listed commands, git), protected files, shared folder refused
- [ ] T030 Autopilot in `Classifier`; the shared folder check in `team up`
- [ ] T031 Tests, then code: log entry with the rule; count in feed and board
- [ ] T032 Tests, then code: the confirmation says that autopilot is not a sandbox
- [ ] T033 E2E: edit, build, test and commit with no question; a file outside goes to the lead (SC-001)

## Slice 5: settings (US5) and closing

- [ ] T034 Tests, then code: `categories`, `escalate`, `escalateAlso`
- [ ] T035 User documentation, `README.md`; run `quickstart.md`

## Dependencies

Slices in order. Inside a slice, tasks in order except `[P]`. Slices 4 and 5 may swap.
