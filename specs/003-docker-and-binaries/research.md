# Research: Docker Image and CLI Binaries (003)

## R1 — Listening address

**Decision**: `ServerOptions.Host` (default `127.0.0.1`), validated by the CLI: an IP address
(`IPAddress.TryParse`) or `localhost`. URL built as `http://{host}:{port}`, with IPv6 in brackets
(`http://[::1]:5199`). Loopback = `localhost` or `IPAddress.IsLoopback`. The warning goes to
stderr so that `--json` output and scripts reading stdout are unaffected.

**Alternatives**: `ASPNETCORE_URLS` (hidden, no validation, no warning); always `0.0.0.0` in the
image without an option (would need a Docker-only code path).

## R2 — Writable data folder

**Decision**: at start, `serve` creates the folder and writes/deletes a probe file; on
`UnauthorizedAccessException` / `IOException` it fails with `validation_error` (field `data-dir`)
naming the folder. Covers a bind mount owned by root in Docker.

## R3 — `team health`

**Decision**: new command `team health [--server URL]` (server from `--server`, else
`.team/config.json` if found, else `http://127.0.0.1:5199`). Prints
`ok · server 0.2.0 · protocol 1.1 · http://127.0.0.1:5199` (or the `HealthDto` with `--json`);
unreachable → `server_unreachable` (exit 20) with a hint ("start it with Docker or `team serve` in
a terminal of its own — never inside an agent session"). No token needed. Used by the image
`HEALTHCHECK` (the aspnet image has no curl) and by agents (TEAM.md).

## R4 — Single version string

**Decision**: `BuildInfo.Version` in Contracts = `AssemblyInformationalVersion` without the
`+commit` suffix; used by `--version` and the health endpoint. The release passes
`-p:Version=X.Y.Z[-pre]` (the tag without `v`).

## R5 — Self-contained executables

**Decision**: `dotnet publish src/AgentTeam.Cli -c Release -r <rid> --self-contained
-p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
-p:EnableCompressionInSingleFile=true -p:PackAsTool=false -p:Version=…`; renamed to
`team-<rid>[.exe]`; `SHA256SUMS` in `sha256sum` format. No trimming / AOT (ASP.NET Core minimal
APIs, MCP SDK and System.Text.Json reflection). Cross-published from Linux for all RIDs
(possible without AOT). Startup is measured in the distribution tests (SC-003); compression is
dropped if it costs more than ~150 ms.

**Alternatives**: framework-dependent executables (need .NET runtime — defeats the goal); Native
AOT (incompatible with the reflection-based libraries today).

## R6 — Install scripts

**Decision**: POSIX `sh` script (works with dash, bash, zsh). Platform from `uname -s`/`uname -m`
(Linux/Darwin × x86_64/amd64, aarch64/arm64); WSL is Linux. Release base
`AGENT_TEAM_RELEASE_URL` (default `https://github.com/f-mantua/agent-team/releases`); latest →
`$base/latest/download/<asset>`, version `X` → `$base/download/vX/<asset>` (GitHub's stable
redirects; no API call, no rate limit). Download with `curl -fsSL` or `wget -qO`, both handle
`file://` for tests. Checksum with `sha256sum` or `shasum -a 256`. Write to a temp file in the
install folder, verify, `chmod +x`, `mv` over the old file (atomic, old one untouched on any
failure). macOS: `xattr -d com.apple.quarantine` best effort. Then run `team --version`.
`install.ps1` mirrors it (`Invoke-WebRequest`, `Get-FileHash`), default
`%LOCALAPPDATA%\Programs\agent-team`, prints the `[Environment]::SetEnvironmentVariable` line
instead of running it.

**Testing**: `uname` faked by a stub first in `PATH`; a local folder laid out like GitHub release
URLs; fake "executables" are small shell scripts printing a version.

## R7 — Image

**Decision**: multi-stage; build on `--platform=$BUILDPLATFORM` with the SDK image, publish
framework-dependent and portable (no RID: the SQLite native libraries for every Linux arch are
included), runtime `aspnet:10.0`. `ENV AGENT_TEAM_HOME=/data`, `/data` created and owned by
`$APP_UID` before `VOLUME`, `USER $APP_UID`, `EXPOSE 5199`,
`HEALTHCHECK CMD ["team","health"]` (5 s interval, 3 s start), `ENTRYPOINT ["team"]`,
`CMD ["serve","--host","0.0.0.0","--data-dir","/data"]`. A `/usr/local/bin/team` wrapper runs
`dotnet /app/team.dll`. SIGTERM is handled by System.CommandLine (process termination timeout =
the existing shutdown timeout). OCI labels (source, licence, version).

`compose.yaml`: service `server`, `image: ghcr.io/f-mantua/agent-team:${AGENT_TEAM_VERSION:-latest}`,
`build: .`, `ports: ["127.0.0.1:5199:5199"]`, named volume `agent-team-data:/data`,
`restart: unless-stopped`.

## R8 — Workflows

**Decision**: `ci.yml` (push/PR: `./scripts/check.sh`). `release.yml`: on `v*` tags,
`workflow_dispatch` and pull requests touching distribution files (dry run). Jobs: `test` →
`binaries` (ubuntu, all RIDs, artifact) → `smoke` (matrix ubuntu/macos-14/windows: run the
platform's executable `--version`, `serve` + `health`; also `install.sh` / `install.ps1` against
the artifact folder) → `release` (tags only: `gh release create`, `--prerelease` if the tag has
`-`, `--latest=false` then) and `image` (tags only: buildx amd64+arm64, push `:X.Y.Z` and, if not
pre-release, `:latest`). Permissions: `contents: write`, `packages: write` only on those jobs.
The GHCR package must be made public once by the maintainer (package settings) — documented.

## R9 — Test gating

`AGENT_TEAM_DIST_TESTS` (publish + run the executable for the current platform) and
`AGENT_TEAM_DOCKER_TESTS` (build and run the image): `skip` (check.sh default) / `require`
(`check.sh --dist`, `--docker`) / unset → try and skip with a reason when the tool (dotnet
publish, docker) is not usable. The install.sh tests always run (they need only `sh`).
