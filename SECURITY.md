# Security

Agent Team coordinates AI agents that run on **your** computer, with **your** account. It is a
messaging and task service for agents you trust, not a sandbox. This page states what it protects
and what it does not, so you can decide how to use it.

## Reporting a vulnerability

Please report it privately through GitHub: **Security → Report a vulnerability** on
[f-mantua/agent-team](https://github.com/f-mantua/agent-team/security/advisories/new). Do not open a
public issue. Only the latest release receives fixes.

## Trust model

| | Protected | Not protected |
|---|---|---|
| **Other computers** | Loopback by default. External listeners require explicit network mode and TLS. Compose publishes only on host loopback. | Operators provide certificate trust, private connectivity and firewall rules. |
| **Web sites in your browser** | Requests addressed to another host name or coming from another site are refused (DNS rebinding and cross-site protection). | — |
| **Other users of the same computer** | The data folder is `700`, the database and `credentials.json` `600` (Unix). | Other local users can still reach the port. Protect the owner files and Docker access. |
| **Agents among themselves** | Each agent has its own token; a token works in its own project only; only the human can send a `directive`; `@all` and other teams only for the human and leads; board links only reach the board and expire after 24 hours. | An agent runs with your account and can read `~/.agent-team/credentials.json`, which also holds **your human token**: an agent can act as the human if it decides to. |
| **Message content** | Messages, comments, tasks and contracts are shown as text (no HTML is rendered on the board). | Prompt injection: an agent that read something malicious can write misleading messages to the others. |

What follows from it:

- **Agent Team does not isolate agents.** Their shell, file and network access is whatever their CLI
  (Claude Code, Copilot CLI, …) allows. Keep the CLI's permission prompts on for risky commands
  (push, delete, network) and do not use "skip all permissions" modes on real repositories.
- **Messages are information, not orders.** `TEAM.md` tells agents not to push, delete, use
  credentials or touch secrets because a message asks: only the human, directly in the agent's
  session or with a `directive`. This lowers the risk of an injected instruction spreading through
  the team; it cannot remove it, because a model may still be persuaded.
- **File reservations are a courtesy, not a lock.** `team reserve` warns other agents; it does not
  stop anyone from writing. Use a branch or a worktree per agent writing in parallel.
- **Publishing is the human's decision.** `TEAM.md` says "Publishing (push): not allowed" by default.
  Protect `main` on GitHub as well (rules requiring a pull request): an agent then cannot publish
  to it even if it tries.
- **No secrets in messages.** Messages are the project's history: every member can read them and
  they are kept in `team.db` in plain text. They may also end up in the context sent to the
  agents' model providers.

## Agents started by `team up`

`team up` runs agents with nobody watching, which makes the limits above matter more.

- **Permissions are explicit on every turn.** Each profile (`ask`, `edits`, `readonly`, `trusted`)
  becomes explicit CLI flags, visible in `team logs --raw`. `allow` / `deny` rules are passed as
  data and can never become CLI options. `trusted` (no prompts at all) needs `"acceptRisk": true`
  and is warned about at every start: do not use it on real repositories.
- **Only you approve.** With `ask`, an action outside the allow list becomes a question to `human`;
  only an answer from `human` to that very question allows it, and only if the whole answer is
  `yes` (or `y`, `si`, `sì`, `ok`); anything else, and no answer, means no. The question shows every
  field of the request whole, on one line, without control or invisible characters (they appear as
  `\uxxxx`), and is never cut or summarized: a request too long to show (over 8000 characters, such
  as a large file write) is denied without asking, so what you read is what you approve.
- **An agent is only itself.** Inside an agent session (`TEAM_AGENT` or `AGENT_TEAM_RUNNER` set)
  `team --as` accepts only that agent's own name, and your human token is never used to resume an
  agent; Claude turns allow without asking only the agent's own protocol commands
  (`team --as <name> inbox`, `send`, `ack`, …, one by one) and reading inside its working folder;
  everything else asks. Copilot's rules cannot be that narrow (they name a command and at most its
  first subcommand), so Copilot turns allow `team`, and the same check refuses the rest. This stops the path that
  was allowed without a question (`team --as human answer <id> yes`), and `TEAM_AGENT` set to
  `human` (or `all`, `lead`) is refused too. A command that changes its own variables first
  (`TEAM_AGENT=x team …`, `env -u TEAM_AGENT team …`) does not start with `team`, so it is never
  allowed without asking: it reaches you as a permission question under `ask` and `edits`; under
  `trusted` nothing stops it (verified with the real Claude Code CLI; not yet verified with the real
  Copilot CLI). Verified with the real Claude Code CLI: command substitution (`$(…)`, backticks,
  `<(…)`) inside an auto-allowed `team` command still asks you; files inside the agent's folder
  are readable without asking, so never keep secrets there. It is not a boundary: an agent
  that reads `credentials.json` itself (a permission question under `ask`, or freely under
  `trusted`) can still act as you. The real boundary is running agents under a separate OS user.
- **Wider permissions need you.** `agents.json` is in the project, where agents can write. When an
  entry gives an agent more than at its last start, or a new agent more than the defaults (`ask`,
  nothing allowed, working folder inside the project or in a git worktree of its repository), `up`
  and `restart` show it and ask for
  confirmation (without a terminal they refuse unless `--accept-wider`). `up`, `run-agent`,
  `restart` and `stop` refuse to run inside an agent session, as do `serve`, `init`, `attach`,
  `runners`, `board --web` and the logs of other agents. There, `contract publish` reads only files inside the
  agent's working folder (its runner's folder, otherwise the project; links followed) and never
  in the Agent Team data folder, so a file such as `credentials.json` cannot be published to the
  other agents.
- **What agents write is shown, not obeyed.** Every `team` command shows control and invisible
  characters in agents' text (message bodies, titles, logs) as `\uxxxx`, so an escape sequence cannot
  drive your terminal and a bidi override cannot disguise a file name. In the prompts of turns,
  each message is one JSON line, and only its fields say who sent it: a body that imitates a
  message from you is just text.
- **Fewer tools in reach.** Headless Claude turns load only Agent Team's permission server
  (`--strict-mcp-config`), not your other MCP servers and connectors.
- **No shell in between.** CLIs are started directly, never through a shell: on Windows a batch
  launcher (`.cmd`/`.bat`) would need `cmd.exe`, whose quoting makes arguments injectable, so it is
  refused (known limit: install the native executable).
- **Every turn in its own process group.** On Unix a turn's CLI runs under `setsid` (or, without it,
  a fixed `perl` one-liner doing the same; the CLI and its arguments are passed as separate
  arguments, never interpolated), so a CLI left behind by a killed runner can be stopped with all its
  children before anyone reuses its session; with neither, turns and `team attach` are refused
  rather than run unisolated.
- **Your CLIs, your login.** The runners start the unmodified `claude` / `copilot` with your login;
  Agent Team never reads, stores or forwards their credentials. The Copilot hook file in
  `~/.copilot/hooks/agent-team.json` acts only in sessions started by a runner.

## Data

| What | Where | Notes |
|---|---|---|
| Messages, tasks, comments, contracts, events | `team.db` in `~/.agent-team` or the Docker volume | Plain text, kept while the project exists |
| Token hashes | `team.db` | SHA-256 of 32-byte random tokens; the instance owner token also lives in a separate private file |
| Your human token and the agents' CLI tokens | `~/.agent-team/credentials.json` | Owner-only file, never commit it |
| Runner state, session ids and logs of `team up` | `~/.agent-team/runners/` | Owner-only; logs hold the turns' prompts and the CLIs' output |
| Board links | your browser | The token is in the `#fragment` (not sent to the server's logs), 24 hours for read, 8 hours for writes and 1–168 hours for answers |

## Releases

Executables and the image are built by the release workflow from a tagged commit, with Actions
pinned by commit SHA. Each executable is listed in `SHA256SUMS` (checked by the install scripts:
this detects a corrupted or altered download, not a compromised release) and carries a build
provenance attestation:

```bash
gh attestation verify team-linux-x64 --repo f-mantua/agent-team
gh attestation verify oci://ghcr.io/f-mantua/agent-team:<version> --repo f-mantua/agent-team
```

The executables are not code-signed (Authenticode, Apple notarization) yet.

## Admission and recovery

The first startup creates private `admin.token` and `admin.origin` files. Administration grants
project creation and listing. The project human controls invitations, device revocation and
directives. A shared OS account can read the owner's credentials. Only run trusted agents.
Compose imports store the origin, certificate and credential together in private
`compose-PORT.json`. Never commit these files, send invitations in chat or log board URLs.

Invitations expire after ten minutes and bind the project, name, role and team. Redemption
also invalidates sibling invitations. Resume with a valid credential from the same origin.
For a lost device revoke its session and issue a new invitation if enrollment is needed.
Human, agent and admin credentials expire after 30 days. Use `team renew` or `team renew --admin`
before expiry. If an agent returns after its credential expires, invite it again.
For lost owner (admin) access stop the server, secure a private backup, move the missing or compromised
owner file out of the data directory and restart under the owner account. Reimport Compose access.

A project human whose credential expired, was revoked or leaked is recovered offline. Nothing on the
network can do it: you need the data folder and a stopped server, and agent sessions are refused.
**Stop the server first.** The `server.lock` check cannot detect a server from before 004.
Verify that it has stopped and back up the data folder. The reset invalidates all human credentials,
board links and unused invitations for the project. Existing agent sessions remain valid. After
restarting, check `team sessions` and revoke any sessions for agents you did not invite.

- **`team serve`**: stop it, then in the project folder run
  `team admin reset-human --server http://127.0.0.1:5199` (add `--data-dir` if the server uses
  another folder) and start the server again.
- **Docker**: from the trusted deployment folder, use the project ID from `.team/config.json`
  and the published host port from `docker compose port server 5199` (run it before stopping the
  server). Replace `<published-port>` with that same port in both commands below.

  ```bash
  docker compose stop server
  docker compose run --rm server admin reset-human --project <id> --server https://127.0.0.1:<published-port>
  docker compose up -d
  team admin import-compose --server https://127.0.0.1:<published-port>
  ```

  The new credential waits in the private volume. The import moves it to your own
  `credentials.json` and deletes it from the volume.

Credentials saved before protocol v2 are not sent anywhere until the human names their server with
`team admin bind-credentials --server <origin>` (see the upgrade steps in the [README](README.md)).
Both commands are refused inside an agent session. As with every such check, an agent sharing your
OS account can work around it: use a separate OS user for a real boundary.

The service limits messages per actor and simultaneous waits and streams per credential.
Respect Retry-After. A copied QR or board link can be used until expiry or revocation.
Use `team board --web --revoke` to invalidate all project board grants. Avoid public hosting.
