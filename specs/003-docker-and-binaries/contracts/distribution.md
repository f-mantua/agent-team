# Distribution contract (003)

## Release assets (GitHub release `vX.Y.Z`)

| Asset | Platform |
|---|---|
| `team-linux-x64` | Linux x86_64 (glibc), WSL |
| `team-linux-arm64` | Linux aarch64 (glibc) |
| `team-osx-x64` | macOS Intel |
| `team-osx-arm64` | macOS Apple silicon |
| `team-win-x64.exe` | Windows x64 |
| `SHA256SUMS` | `<sha256>  <asset>` per line |

Pre-release when the version contains `-`; such releases do not become "latest".

## Image

`ghcr.io/f-mantua/agent-team:X.Y.Z` and `:latest` (non-pre-release), linux/amd64 + linux/arm64.
Entrypoint `team`, default command `serve --host 0.0.0.0 --data-dir /data`, volume `/data`,
port 5199, non-root user, health check `team health`.

## install.sh

```
curl -fsSL https://raw.githubusercontent.com/f-mantua/agent-team/main/install.sh | sh
curl -fsSL …/install.sh | sh -s -- 0.2.0          # a given version
```

| Variable | Default |
|---|---|
| `AGENT_TEAM_VERSION` | latest (argument wins) |
| `AGENT_TEAM_INSTALL_DIR` | `~/.local/bin` |
| `AGENT_TEAM_RELEASE_URL` | `https://github.com/f-mantua/agent-team/releases` |

URLs: latest `$URL/latest/download/<asset>`; version `$URL/download/v<version>/<asset>`.

Exit codes: 0 installed; 1 any failure (message on stderr starting with `install.sh: `). On
failure an existing `team` is untouched. Output on success: `Installed team <version> in <dir>`,
the PATH hint when `<dir>` is not on PATH (`export PATH="<dir>:$PATH"` for the shell profile),
and next steps.

## install.ps1

```
irm https://raw.githubusercontent.com/f-mantua/agent-team/main/install.ps1 | iex
```

Same variables (`$env:AGENT_TEAM_VERSION`, `$env:AGENT_TEAM_INSTALL_DIR` default
`%LOCALAPPDATA%\Programs\agent-team`, `$env:AGENT_TEAM_RELEASE_URL`); installs `team.exe`; prints
the PATH command instead of running it.
