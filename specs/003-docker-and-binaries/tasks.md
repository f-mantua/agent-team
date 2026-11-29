# Tasks: Docker Image and CLI Binaries (003)

**Input**: [spec.md](spec.md), [plan.md](plan.md), [research.md](research.md),
[contracts/](contracts/), [quickstart.md](quickstart.md). TDD: every implementation task follows
its failing test.

## Phase 1: Setup

- [x] T001 Create `tests/AgentTeam.Distribution.Tests` (xUnit v3, added to `AgentTeam.slnx`) with `DistMode` gating helper (`AGENT_TEAM_DIST_TESTS`, `AGENT_TEAM_DOCKER_TESTS`: skip / require / unset = try) and `RepoRoot` locator
- [x] T002 `scripts/check.sh`: `--dist` and `--docker` flags setting the variables to `require` (default `skip`)

## Phase 2: Foundational

- [x] T003 Test: `team --version` and `GET /health` report the same version string → `src/AgentTeam.Contracts/BuildInfo.cs`, used by `CliApp` and `HealthEndpoints`

## Phase 3: User Story 3 — listening address (P2, needed by US2)

- [x] T004 [US3] Tests in `tests/AgentTeam.Cli.Tests/ServeHostTests.cs`: default host prints no warning; `--host 0.0.0.0` answers on 127.0.0.1 and prints the warning on stderr; `--host ::1` / `localhost` no warning; `--host "not an ip"` → exit 2, field host; startup line shows host
- [x] T005 [US3] `ServerOptions.Host`, URL with IPv6 brackets in `src/AgentTeam.Server/ServerHost.cs`; `--host`, validation and warning in `src/AgentTeam.Cli/Commands/ServeCommand.cs`
- [x] T006 [US3] Test: data folder not writable → exit 2 naming the folder; implement probe in `ServeCommand`
- [x] T007 [US3] Tests in `tests/AgentTeam.Cli.Tests/HealthCommandTests.cs`: ok line and `--json` against a running server; no server → exit 20 with the hint; `--server` and `.team/config.json` honoured → `src/AgentTeam.Cli/Commands/HealthCommand.cs`

## Phase 4: User Story 1 — executables and install (P1)

- [x] T008 [US1] `scripts/publish-binaries.sh <version> [rid…]` → `dist/team-<rid>[.exe]` + `SHA256SUMS`
- [x] T009 [US1] Gated test `BinaryTests`: publish for the current platform, run `--version` (= given version, < 1 s), `serve` + `health` from the single file with no `DOTNET_ROOT`
- [x] T010 [US1] Tests `InstallScriptTests` (fake `uname`, `file://` release): latest; given version (arg and variable); checksum mismatch keeps the old file; unsupported platform; missing asset; PATH hint when not on PATH and none when on PATH; install folder created; not writable → error
- [x] T011 [US1] `install.sh` at the repository root
- [x] T012 [US1] `install.ps1` at the repository root (tested in CI on Windows, and by `InstallScriptTests` when `pwsh` exists)

## Phase 5: User Story 2 — Docker (P1)

- [x] T013 [US2] (green in CI: release workflow, job `test`, `check.sh --docker`) Gated test `DockerTests`: build image; run with a random host port bound on 127.0.0.1; health healthy < 10 s; user not root; `team health` inside; create a project via REST, recreate the container with the same volume, project still there; stop < 6 s
- [x] T014 [US2] `Dockerfile`, `.dockerignore`, `compose.yaml`

## Phase 6: User Story 4 — release automation (P2)

- [x] T015 [US4] `.github/workflows/ci.yml` (check.sh on push/PR)
- [x] T016 [US4] `.github/workflows/release.yml` (test → binaries → smoke matrix incl. install scripts → release + image on tags; dry run on PR / dispatch)

## Phase 7: User Story 5 — docs (P3)

- [x] T017 [US5] README: quick start (Docker + executable, executable + `team serve`), contributors' .NET path, upgrading, data location, "What goes in the repo and what does not", unsigned-binary notes, port conflicts
- [x] T018 [US5] `src/AgentTeam.Cli/Templates/TEAM.md` and `ServerInstructions`: check `team health`, never start a server; `docs/ROADMAP.md`

## Phase 8: Polish

- [x] T019 `./scripts/check.sh`, `--dist`, `--docker` green (2026-11-29, Docker Engine on WSL); quickstart walk-through: compose up, health, existing database migrated into the volume, board live

## Dependencies

T001–T003 → T004–T007 → T008–T012 → T013–T014 (needs T007 for the health check) → T015–T016 →
T017–T019.

## Phase 9: Security and design review (2026-11-29, OWASP Top 10:2025)

- [x] T020 A01/A02 DNS rebinding: `HostGuard` rejects foreign `Host` / `Origin` with `forbidden_origin` (protocol §7b)
- [x] T021 A01 board link tokens limited to the board endpoints and valid 24 hours (protocol §7)
- [x] T022 A02 data folder `700`, database `600`
- [x] T023 browser opener: only a link to the project's board on the same server
- [x] T024 README: trust model of `join` (no token) stated correctly
- [x] T025 D1 `EnumText` (one enum parser; REST no longer accepts numbers), D2 `RequireProjectAsync` as a store-session extension, D3 `BoardService` → `WebBoardService`
- [ ] T026 A07 `join` secret per project — superseded by invitations and authenticated resume (ROADMAP "004 — Network and phone"); deferred to the LAN/phone feature: on a single-user machine only code already running as the user can reach the server, and it can read the credentials anyway; the risk is real only once the server is shared
- [x] T027 A01 decided: messages are visible to the whole project and kept as its history (protocol §6b, TEAM.md: no secrets in messages); test `Any_project_member_can_read_a_thread_it_was_not_addressed_in`
- [x] T028 A03/A08 Actions pinned by commit SHA, `.github/dependabot.yml` (Actions, NuGet, Docker), build provenance attestations for executables and image; D4 `MessageRules` and `AddressResolver` split out of `MessagingService`
