# CLI contract changes (003)

## `team serve`

```
team serve [--port 5199] [--host 127.0.0.1] [--data-dir PATH]
```

- `--host`: IP address (v4/v6) or `localhost`. Invalid → `validation_error` (exit 2), field `host`.
- Not loopback → stderr, before serving:
  `warning: listening on <host>, not only on this computer. Some endpoints need no token and
  traffic is not encrypted. In Docker, publish the port on 127.0.0.1 only (-p 127.0.0.1:5199:5199).`
- Startup line (stdout): `Agent Team server listening on http://<host>:<port> (data: <dir>). Press Ctrl+C to stop it.`
- Data folder not writable → `validation_error` (exit 2), field `data-dir`:
  `The data folder <dir> is not writable by this user. …`

## `team health` (new)

```
team health [--server URL] [--json]
```

- No token, no project needed (uses `.team/config.json` for the server URL if present).
- OK (exit 0): `ok · server <version> · protocol <protocol> · <url>`; `--json` → `HealthDto`.
- Unreachable → `server_unreachable` (exit 20):
  `No Agent Team server answers at <url>. Start it with Docker (docker compose up -d) or with
  'team serve' in a terminal of its own; never inside an agent session.`

## `team --version`

Prints `BuildInfo.Version` (e.g. `0.2.0`, `0.2.0-rc.1`); the health endpoint reports the same.
