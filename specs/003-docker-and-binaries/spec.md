# Feature Specification: Docker Image and CLI Binaries

**Feature Branch**: `003-docker-and-binaries`

**Created**: 2026-11-29

**Status**: Draft

**Input**: User description: "Docker image for the server and self-contained CLI binaries, so that someone can try Agent Team without installing .NET. (1) `team serve` gains `--host` (default 127.0.0.1; a warning when the address is not loopback). (2) A Docker image that runs the server as a non-root user, data in a volume, plus a compose file that publishes the port on 127.0.0.1 only and restarts automatically; the image also contains `team` for occasional admin commands. (3) The CLI published as a single self-contained executable per platform (linux-x64, linux-arm64, osx-x64, osx-arm64, win-x64), attached to GitHub Releases by a workflow on version tags, which also pushes the image to GHCR. (4) Install scripts (`install.sh`, `install.ps1`) that download the right binary from the latest (or a given) release into a user folder without root, verify its checksum, and explain PATH. (5) README: quick start with Docker + binary, and 'What goes in the repo and what does not'. The dotnet tool install stays for contributors. The CLI is NOT run in Docker. Network exposure to other devices is out of scope. Everything in English. Strict TDD."

## Context

Features 001 and 002 work, and the repository is now public. Today, trying Agent Team requires
installing the .NET 10 SDK, cloning the repository, building it and installing a dotnet tool;
then `team serve` must be kept running in a terminal of its own. In the first real trial an agent
asked to install it started the server inside its own session, where it died with the session.
This feature makes the first run short and robust: the server runs as a service (Docker), and the
`team` command is a single file downloaded by a script, with nothing else to install.

The CLI itself is deliberately **not** containerised: it works in the project folder, uses the
local credentials, talks to `127.0.0.1` and opens the local browser; agents call it many times per
session and need it to start instantly.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Install `team` with one command, no .NET (Priority: P1)

A newcomer on Linux, macOS, WSL or Windows runs one documented command. It downloads the `team`
executable for their system from the project's releases, checks that the download is intact,
places it in a folder of their own (no administrator rights) and tells them how to put that
folder on their PATH if it is not there already. `team --version` then works on a machine with no
.NET installed.

**Why this priority**: The CLI is needed in every scenario (also with the Docker server); removing
the .NET prerequisite is the biggest barrier to trying the project.

**Independent Test**: On a clean machine (or container) without .NET, run the install command
against a release; `team --version` prints the release version, and `team serve` starts.

**Acceptance Scenarios**:

1. **Given** a Linux x64 machine without .NET, **When** the user runs the install command,
   **Then** `team` is installed in their user folder and `team --version` prints the release
   version.
2. **Given** the install folder is not on PATH, **When** the install finishes, **Then** the
   script prints the exact line to add to the shell profile.
3. **Given** a specific version is requested, **When** the user runs the install command with
   that version, **Then** that version is installed instead of the latest.
4. **Given** the downloaded file does not match the published checksum, **When** the script
   verifies it, **Then** nothing is installed and the script exits with an error that says so.
5. **Given** an unsupported system (e.g. 32-bit), **When** the user runs the install command,
   **Then** the script stops with a message that lists the supported systems.
6. **Given** `team` is already installed, **When** the user runs the install command again,
   **Then** it is replaced by the requested version.

---

### User Story 2 - Run the server as a service with Docker (Priority: P1)

A user with Docker starts the server with one command. It keeps running in the background,
starts again after a crash or a reboot, keeps its data across restarts and upgrades, and is
reachable only from the same computer. Agents and the CLI on that computer use it exactly as they
use `team serve` today; `team board --web` opens the board as before.

**Why this priority**: It removes "keep a terminal open with `team serve`" and the risk of an
agent starting the server inside its own session.

**Independent Test**: Start the server with the compose file, run `team init`, `team join`,
`team send` and `team board --web` from the host; restart the container and verify the project
and messages are still there.

**Acceptance Scenarios**:

1. **Given** Docker is installed, **When** the user runs the documented compose command,
   **Then** the server is up within 10 seconds and `team init` in a project folder succeeds
   against it.
2. **Given** the server runs in Docker and a project has messages, **When** the container is
   recreated (stop, remove, start again, or a newer image), **Then** projects, agents, messages
   and tasks are all still there.
3. **Given** the default compose file, **When** another device on the same network tries to
   reach the server port, **Then** the connection is refused (the port is published on the
   computer's loopback only).
4. **Given** the container runs, **When** the server process inside it crashes or the computer
   restarts, **Then** the server comes back without user action.
5. **Given** the container runs, **When** the user runs an admin command inside it (the version,
   or checking that the server answers), **Then** it works without installing anything on the
   host.
6. **Given** the container runs, **When** its health is checked, **Then** Docker reports it
   healthy once the server answers.

---

### User Story 3 - Choose the address the server listens on (Priority: P2)

A user (or the Docker image) can tell `team serve` which address to listen on. The default stays
the computer's loopback. When an address other than loopback is chosen, the server prints a clear
warning that some endpoints are not authenticated and that traffic is not encrypted.

**Why this priority**: It is what makes the Docker image possible; on its own it is a small
advanced option.

**Independent Test**: Start `team serve --host 0.0.0.0` on a free port; the server answers on
127.0.0.1 and prints the warning; `team serve` without the option prints no warning and listens on
loopback only.

**Acceptance Scenarios**:

1. **Given** no `--host`, **When** the server starts, **Then** it listens on 127.0.0.1 only and
   prints no warning.
2. **Given** `--host 0.0.0.0`, **When** the server starts, **Then** it listens on all addresses
   and prints the warning.
3. **Given** `--host ::1` or `--host localhost`, **When** the server starts, **Then** it prints no
   warning (still loopback).
4. **Given** an invalid address (e.g. `--host not an ip`), **When** the server starts, **Then** it
   exits with a validation error naming the option.

---

### User Story 4 - Publish a release from a version tag (Priority: P2)

The maintainer pushes a version tag. Automation builds and tests the code, produces the five
executables with a checksum file, creates the GitHub release with them attached, and publishes the
server image for x64 and arm64 tagged with the version and `latest`.

**Why this priority**: Without it, stories 1 and 2 need manual uploads; but it can be done by
hand the first time.

**Independent Test**: Push a pre-release tag on a fork or run the workflow manually; the release
page lists the five executables and the checksum file, and the image can be pulled by version.

**Acceptance Scenarios**:

1. **Given** a tag `vX.Y.Z` is pushed, **When** the automation finishes, **Then** the release
   `vX.Y.Z` has `team-linux-x64`, `team-linux-arm64`, `team-osx-x64`, `team-osx-arm64`,
   `team-win-x64.exe` and `SHA256SUMS`.
2. **Given** the same tag, **When** the automation finishes, **Then** the image is available as
   `:X.Y.Z` and `:latest` for linux/amd64 and linux/arm64.
3. **Given** a test fails, **When** the automation runs, **Then** nothing is published.
4. **Given** the released executables, **When** `--version` is run on each, **Then** it prints
   `X.Y.Z` (the tag without `v`).
5. **Given** the tag is a pre-release (e.g. `v0.2.0-rc.1`), **When** it is published, **Then**
   the release is marked as pre-release and `latest` (release and image) is not moved.

---

### User Story 5 - Know what goes in the repository (Priority: P3)

A user reading the README understands which Agent Team files belong in their project repository
(shared, no secrets) and which stay on their computer (tokens, database), with Docker and without.

**Why this priority**: The repository is public and users will ask; it is documentation only.

**Independent Test**: Read the README section and compare with the files created by `team init`
and `team join`.

**Acceptance Scenarios**:

1. **Given** the README, **When** a user looks for what to commit, **Then** it lists
   `.team/config.json`, `.mcp.json` and `TEAM.md` as shared and secret-free, and
   `~/.agent-team/credentials.json` and the database (in `~/.agent-team` or the Docker volume) as
   local and never committed.

---

### Edge Cases

- The install folder does not exist → created. The folder is not writable → error naming it.
- Neither `curl` nor `wget` available (install.sh) → error saying which tool is needed.
- No checksum tool available (`sha256sum` / `shasum`) → error; never install unverified.
- macOS quarantine on a downloaded executable → the script removes the quarantine attribute from
  the installed file (best effort) so that it runs.
- The release has no asset for the detected platform → error with the list of assets.
- Network error or release not found (wrong version) → error naming the version and the URL.
- Data volume owned by another user (e.g. a bind-mounted folder) → the server fails at start with
  a message that names the folder and says it must be writable.
- Port 5199 already used on the host (e.g. a `team serve` still running) → compose fails to start
  and the README says to stop the other server or change the published port.
- Two servers (a local `team serve` and the container) must not be used at the same time on the
  same port; the README says which one to choose.
- The executable is started on an old system missing required native libraries → the README
  lists the minimum supported systems.

## Requirements *(mandatory)*

### Functional Requirements

**Server address**

- **FR-001**: `team serve` MUST accept `--host <address>`, defaulting to `127.0.0.1`; accepted
  values are IPv4/IPv6 addresses, `localhost`, `0.0.0.0` and `::`.
- **FR-002**: When the address is not a loopback address, the server MUST print, before it starts
  serving, a warning that (a) some endpoints are unauthenticated, (b) traffic is not encrypted,
  and (c) in Docker the port should be published on 127.0.0.1 only.
- **FR-003**: An invalid `--host` MUST end with `validation_error` (exit code as for other
  validation errors) naming the option.
- **FR-004**: The startup line MUST show the actual address and port listened on.
- **FR-005**: A data folder that cannot be written MUST stop the server at start with an error
  that names the folder.

**Docker image**

- **FR-006**: The project MUST provide a container image that runs the server with
  `--host 0.0.0.0`, data in `/data` (declared as a volume) and port 5199 exposed.
- **FR-007**: The server in the image MUST run as a non-root user.
- **FR-008**: The image MUST contain the `team` command, usable for admin commands inside the
  container (at least `--version` and the health check of FR-009a).
- **FR-009a**: A new `team health` command MUST report whether a server answers at the configured
  (or given) address, with its version, without needing a token or a project; when none answers it
  MUST fail with `server_unreachable` and say how to start one (Docker, or `team serve` in its own
  terminal, never inside an agent session).
- **FR-009**: The image MUST declare a health check based on the server's health endpoint, using
  only what is in the image.
- **FR-010**: The image MUST stop cleanly (within the existing shutdown timeout) on the
  container stop signal, so that no data is lost.
- **FR-011**: The project MUST provide a compose file that publishes the port on `127.0.0.1`
  only, mounts a named volume on `/data` and restarts the server unless stopped.
- **FR-012**: The image MUST be built for linux/amd64 and linux/arm64.

**Executables and releases**

- **FR-013**: The CLI MUST be publishable as one self-contained executable per platform
  (linux-x64, linux-arm64, osx-x64, osx-arm64, win-x64) that runs without .NET installed and
  includes everything `team` does today (server, board page, templates, database engine).
- **FR-014**: `team --version` MUST print the release version (from the tag) for executables,
  image and dotnet tool alike.
- **FR-015**: A version tag `v*` MUST trigger automation that runs the full test suite, and only
  if it passes builds the executables, writes `SHA256SUMS`, creates the GitHub release with them
  and publishes the image (version tag, plus `latest` for non-pre-releases).
- **FR-016**: The same automation MUST be runnable on demand without publishing (dry run), to
  check that the executables and the image build.
- **FR-017**: The dotnet tool installation (`scripts/install-cli.sh`) MUST keep working for
  contributors.

**Install scripts**

- **FR-018**: `install.sh` (Linux, macOS, WSL) and `install.ps1` (Windows) MUST detect the
  platform, download the matching executable and `SHA256SUMS` from the latest release, or from the
  version given (argument or `AGENT_TEAM_VERSION`), verify the checksum and install the file as
  `team` (`team.exe` on Windows).
- **FR-019**: Default install folder: `~/.local/bin` (Linux/WSL/macOS) and
  `%LOCALAPPDATA%\Programs\agent-team` (Windows); overridable (`AGENT_TEAM_INSTALL_DIR`). No
  administrator rights are needed.
- **FR-020**: If the install folder is not on PATH, the script MUST print how to add it; it MUST
  NOT modify shell profiles or PATH by itself.
- **FR-021**: On any failure (download, checksum, unsupported platform, folder not writable) the
  script MUST exit non-zero, leave any previously installed `team` untouched and print the cause.
- **FR-022**: The download location MUST be overridable (`AGENT_TEAM_RELEASE_URL`) so that the
  scripts can be tested against a local folder and used with forks.
- **FR-023**: After installing, the script MUST print the installed version (by running it) and
  the next steps (start the server with Docker or `team serve`, then `team init`).

**Documentation**

- **FR-024**: The README MUST start the install section with the two quick paths (Docker server
  + executable; executable only with `team serve`), keep the .NET path for contributors, and
  keep the warning that `team serve` must not run inside an agent session (with Docker this is no
  longer needed).
- **FR-025**: The README MUST contain the section "What goes in the repo and what does not"
  (see User Story 5), and explain upgrading (re-run the install script; pull the new image) and
  where the data lives.
- **FR-026**: `TEAM.md` and the agent-installation notes MUST tell agents to check whether a
  server is already running (Docker or `team serve`) and never start one themselves.

### Key Entities

- **Release**: a version (`X.Y.Z`, from tag `vX.Y.Z`), its five executables, `SHA256SUMS` (one
  `sha256  filename` line per executable) and the matching image tags.
- **Install target**: platform identifier (`os-arch`), install folder, installed version.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: On a machine with Docker and nothing else, a new user goes from zero to a running
  server and a working `team` command in under 2 minutes, with two documented commands.
- **SC-002**: The `team` executable runs on all five platforms without .NET installed (verified
  automatically for at least linux-x64 and win-x64 on every release; osx-arm64 was dropped on
  2026-12-29 because hosted macOS runners are often not acquired).
- **SC-003**: A short `team` command (e.g. `--version`, `inbox`) from the executable completes in
  under 1 second on a typical laptop.
- **SC-004**: Recreating the server container loses no data (100% of projects, messages and tasks
  still present).
- **SC-005**: With the default compose file, the server is reachable from the same computer and
  from no other device.
- **SC-006**: A corrupted or tampered download is never installed (checksum failure always
  stops the script).
- **SC-007**: Publishing a release needs one action from the maintainer (pushing the tag).

## Assumptions

- Images are published to the GitHub Container Registry of the repository
  (`ghcr.io/f-mantua/agent-team`); executables to its GitHub Releases. Both are public, as the
  repository is.
- Executables are not code-signed in this version; the README explains the macOS and Windows
  warnings (quarantine attribute, SmartScreen "More info → Run anyway").
- Minimum systems follow the .NET 10 runtime support (e.g. glibc-based Linux; Alpine/musl is not
  provided in this version).
- The server keeps the existing default port (5199) and health endpoint.
- The first release (v0.2.0) is tagged by the maintainer after this feature is merged; pushing
  tags and publishing are done only with the maintainer's go-ahead.
- Exposing the server to other devices (phone), TLS and authentication of every endpoint are out
  of scope (a later feature).
