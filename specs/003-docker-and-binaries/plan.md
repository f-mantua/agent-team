# Implementation Plan: Docker Image and CLI Binaries

**Branch**: `003-docker-and-binaries` | **Date**: 2026-11-29 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `/specs/003-docker-and-binaries/spec.md`

## Summary

Make Agent Team installable without .NET. `team serve` gains `--host` (loopback by default, warning
otherwise) and a writable-data-folder check; a new `team health` command reports whether a server
answers (used by the image health check and by agents before they would ever think of starting a
server). The CLI is published as self-contained single-file executables for five platforms by a
script, released by a tag-triggered GitHub Actions workflow that also builds a multi-arch image
for GHCR. `install.sh` / `install.ps1` download, verify and install the executable. Tests for the
scripts, the executables and the image live in a new `tests/AgentTeam.Distribution.Tests`
project, gated like the browser tests (see [research.md](research.md)).

## Technical Context

**Language/Version**: C# / .NET 10 (CLI, tests); POSIX sh (install.sh), PowerShell 5.1+/7
(install.ps1); Dockerfile; GitHub Actions YAML.

**Primary Dependencies**: no new runtime dependency. Images: `mcr.microsoft.com/dotnet/sdk:10.0`
(build) and `mcr.microsoft.com/dotnet/aspnet:10.0` (runtime). Actions: `actions/checkout`,
`actions/setup-dotnet`, `docker/setup-qemu-action`, `docker/setup-buildx-action`,
`docker/login-action`, `docker/build-push-action`, `gh` (preinstalled on runners).

**Storage**: unchanged; in Docker the data folder is the `/data` volume.

**Testing**: xUnit v3 (CLI tests for `--host`, `health`, data folder); new
`tests/AgentTeam.Distribution.Tests`: install.sh against a local fake release (fast, always
runs where `sh` exists), executables (`AGENT_TEAM_DIST_TESTS`), image (`AGENT_TEAM_DOCKER_TESTS`),
both `skip` / `require` / unset = try. CI runs the executables on Linux, macOS and Windows.

**Target Platform**: linux-x64, linux-arm64, osx-x64, osx-arm64, win-x64; image linux/amd64,
linux/arm64.

**Project Type**: existing multi-project solution + distribution files.

**Performance Goals**: short commands from the executable < 1 s (SC-003); server healthy in the
container < 10 s.

**Constraints**: loopback by default everywhere (compose publishes on 127.0.0.1); non-root
container; no installer modifies PATH or shell profiles; never install an unverified download.

**Scale/Scope**: 2 CLI options/commands, 1 Dockerfile, 1 compose file, 2 install scripts, 1
publish script, 2 workflows, README sections.

## Constitution Check

| Principle | Check | Status |
|---|---|---|
| I. Protocol-First | No protocol change; `team health` uses the existing health endpoint (documented in `docs/protocol/v1.md`, unchanged). | ✅ |
| II. One Core, thin adapters | Only CLI/host options and distribution files; no domain logic. | ✅ |
| III. Agent-Agnostic | Agents use the same `team` command; `TEAM.md` tells every agent to check `team health` and never start a server. | ✅ |
| IV. TDD + contract tests | Each option/command test-first; scripts tested against a fake release; executables and image covered by gated tests and CI. | ✅ |
| V. Local-First & Simplicity | Loopback by default; Docker optional; executables have no extra runtime. | ✅ |
| VI. Durability & Observability | Volume keeps data; clean stop on SIGTERM; health check. | ✅ |
| VII. Human in Command | Releases only on a maintainer's tag; installers never change PATH. | ✅ |
| Language rule | All files in English. | ✅ |

Post-design re-check: no violations.

## Project Structure

```text
specs/003-docker-and-binaries/{spec,plan,research,quickstart,tasks}.md, contracts/{cli,distribution}.md
src/AgentTeam.Server/ServerOptions.cs, ServerHost.cs      # Host, URL with IPv6 brackets
src/AgentTeam.Contracts/BuildInfo.cs                       # one version string (informational)
src/AgentTeam.Server/Rest/HealthEndpoints.cs               # uses BuildInfo
src/AgentTeam.Cli/Commands/ServeCommand.cs                 # --host, warning, writable data dir
src/AgentTeam.Cli/Commands/HealthCommand.cs                # team health
src/AgentTeam.Cli/Templates/TEAM.md                        # check team health, never start a server
Dockerfile, .dockerignore, compose.yaml
install.sh, install.ps1                                    # repo root: short raw URLs
scripts/publish-binaries.sh                                # dist/team-<rid>[.exe] + SHA256SUMS
.github/workflows/ci.yml, .github/workflows/release.yml
tests/AgentTeam.Cli.Tests/{ServeHostTests,HealthCommandTests}.cs
tests/AgentTeam.Distribution.Tests/                        # InstallScript, Binaries, Docker
README.md, docs/ROADMAP.md
```

**Structure Decision**: install scripts at the repository root so that the one-liner is short
(`https://raw.githubusercontent.com/f-mantua/agent-team/main/install.sh`); everything else in the
existing layout.

## Parallelization

Small feature; done sequentially in one track: CLI options → publish script + install scripts →
Docker → workflows → docs.

## Complexity Tracking

None.
