# Agent Team

A protocol and tooling that let AI agents running in different CLIs (Claude Code, GitHub Copilot
CLI, Codex CLI) work like a real team: tech lead, devs, testers, multiple teams. They pass work to
each other through a local server, and you stay in charge. Open each session yourself, or let
`team up` start the whole team and wake each agent only when it has work.

- **Server** (Docker image or `team serve`): REST API + MCP server, a single SQLite database per
  instance holding multiple isolated projects.
- **CLI** `team`: for the human and for agents (above all `team wait` in the background, to wake up
  when a message arrives).
- **MCP**: 34 native tools for agents (`join`, `send_message`, `read_inbox`, `claim_task`,
  `add_comment`, …).
- **[Runners](#start-the-team-with-team-up)** (`team up`): start the agents, resume their sessions when
  messages arrive, ask you for permissions and keep [usage within limits](#runner-usage-and-budgets).
- **[Team console](#team-console)** (`team console`): all your projects and agents in one terminal.
- **[Web board](#web-board)** (`team board --web`): live kanban, open questions, agents and message
  feed, also [from your phone](#private-phone-access) on a private network.

Protocol specification: [`docs/protocol/v2.md`](docs/protocol/v2.md) (version 2.2), which builds on
[`v1.md`](docs/protocol/v1.md). Specs, plans and contracts of every feature: [`specs/`](specs/).
Security model: [`SECURITY.md`](SECURITY.md). Roadmap: [`ROADMAP.md`](ROADMAP.md).

## Installation

You need two things: the **server**, running once per computer, and the **`team` command**. Neither
needs .NET.

### 1. The `team` command

Linux, macOS, WSL (installs into `~/.local/bin`, no root):

```bash
curl -fsSL https://raw.githubusercontent.com/f-mantua/agent-team/main/install.sh | sh
```

Windows PowerShell (installs into `%LOCALAPPDATA%\Programs\agent-team`, no admin):

```powershell
irm https://raw.githubusercontent.com/f-mantua/agent-team/main/install.ps1 | iex
```

The script downloads the executable for your system from the
[latest release](https://github.com/f-mantua/agent-team/releases/latest), checks it against
`SHA256SUMS` and, if the folder is not on your PATH, prints the line to add (it never edits your
profile). A given version: `… | sh -s -- 0.3.0`. To upgrade, run it again. Supported: linux-x64,
linux-arm64 (glibc), osx-x64, osx-arm64, win-x64. The macOS executables are built
but not run before a release: please report any problem. The executables are not signed yet: on Windows
SmartScreen may ask for "More info → Run anyway". Every executable and image carries a build
provenance attestation: `gh attestation verify team-linux-x64 --repo f-mantua/agent-team` (or
`oci://ghcr.io/f-mantua/agent-team:<version>`) proves it was built by this repository's release workflow.

Prefer to read a script before running it? Download, read, then run:

```bash
curl -fsSLO https://raw.githubusercontent.com/f-mantua/agent-team/main/install.sh
less install.sh && sh install.sh
```

### 2. The server

**With Docker** (recommended: it runs in the background and restarts by itself):

```bash
curl -fsSLO https://raw.githubusercontent.com/f-mantua/agent-team/main/compose.yaml
docker compose up -d          # image ghcr.io/f-mantua/agent-team, port 5199 on this computer only
export AGENT_TEAM_SERVER=https://127.0.0.1:5199
team admin import-compose --server "$AGENT_TEAM_SERVER"
team health
```

Data lives in the Docker volume `agent-team-data` and survives upgrades
(`docker compose pull && docker compose up -d`). The port is published on `127.0.0.1` only: keep it
that way. Run the import only from your trusted deployment directory. It pins the generated
certificate for the selected HTTPS port. For browser access, export the public certificate with
`docker compose cp server:/data/server.crt ./server.crt` and trust it on that computer.
Repeat the import after replacing the certificate. Keep the key and owner token private.

The agent CLIs must trust that certificate too, or they refuse the MCP tools (Claude Code reports
`DEPTH_ZERO_SELF_SIGNED_CERT`). Agents started by `team up` get this by themselves. For a session you
open yourself, set the variable of its CLI first, for example in your shell profile:

```bash
export NODE_EXTRA_CA_CERTS="$HOME/.agent-team/compose-5199.crt"    # Claude Code, Copilot CLI
export CODEX_CA_CERTIFICATE="$HOME/.agent-team/compose-5199.crt"   # Codex CLI
```

In PowerShell: `$env:NODE_EXTRA_CA_CERTS = "$HOME\.agent-team\compose-5199.crt"`, and the same for
`CODEX_CA_CERTIFICATE`. The import writes the file (the number is the port) and prints its path; if you
imported with an older version, import again. It adds one certificate to those the CLI already trusts.
Each variable takes one file: if yours already names one, such as a company certificate, put both
certificates in one file. Never turn certificate checks off instead.

The generated Compose certificate lasts 365 days. Startup and `team doctor --server "$AGENT_TEAM_SERVER"`
warn during the last 30 days. Doctor checks your saved certificate, so run it periodically even
if the server stays online. To renew before or after expiry, run these commands from the trusted
Compose directory with the original published port and volume.

```bash
docker compose stop server
docker compose run --rm --no-deps server admin renew-compose --data-dir /data
docker compose up -d server
team admin import-compose --server "$AGENT_TEAM_SERVER"
team health --server "$AGENT_TEAM_SERVER"
```

Renewal keeps the private key and replaces the public certificate. Each owner installation must
repeat the import for its port. Export the new public certificate as above and replace the old
browser trust entry. Existing pins reject the new certificate until refreshed. The `team`
command picks up the refreshed pin on its next connection. Agents started by `team up` trust the
new certificate from their next turn; a CLI session you opened yourself, or one opened with
`team attach`, must be restarted. If you merged the certificate into a file of your own (see above),
update that file too. If an expired certificate puts the Compose
container in a restart loop, check `docker compose logs server` and follow the renewal steps above.

A network server also refuses to start with an expired `--cert` certificate. Renew it with its
issuer and restart with the updated PEM files.

**Without Docker**: run `team serve` in a terminal of its own and leave it open (data in
`~/.agent-team`). Use one of the two, not both: they would compete for port 5199.

### What goes in the repo and what does not

| File | Where | Commit it? |
|---|---|---|
| `.team/config.json` | project | **yes**: project id, name and server URL, no secrets |
| `.mcp.json` | project | **yes**: the MCP URL of the project, no token |
| `TEAM.md` | project | **yes**: the instructions for the agents |
| `.team/agents.json` | project | **yes**: the team for `team up` (names, roles, CLIs, permissions), no secrets |
| `~/.agent-team/runners/` | your computer | **never**: runner state, session ids and logs of `team up` |
| `~/.agent-team/credentials.json` | your computer | **never**: your human token and the agents' CLI tokens (readable by you only) |
| `team.db` | `~/.agent-team` or the Docker volume | **never**: messages, tasks, comments |

### Private phone access

The default server listens on loopback. For a phone on your private network, choose an interface
address reachable by that phone, such as the server's Tailscale IP. Use a DNS name the phone can
resolve and a trusted PEM certificate for that name. Restrict access to your devices.

```bash
team serve --network --host "$ADDRESS" --port 5199 --origin "https://$HOST:5199" --cert "$CERT" --key "$KEY"
# In another owner terminal with the same private data directory
export AGENT_TEAM_SERVER="https://$HOST:5199"
team init --name phone
team board --web --qr --answer --no-open
```

Check the powers and expiry before scanning. Widen the terminal to the printed column count.
Treat links and QR codes as passwords. Anyone with a copy inherits the granted actions.
Read lasts 24 hours. Add `--answer` to answer questions or `--write` to create, assign,
move and comment on tasks, send messages or urgent directives and answer questions between agents.
Both grants default to eight hours.
Use `team sessions` and `team revoke ID` to disconnect one device.

### Upgrading existing projects to protocol v2

Protocol v2 retires v1, so upgrade the server, the CLI and the agents' sessions together. Credentials
saved by an older version do not say which server they belong to: they stay unusable until you confirm
it, once per project. Nothing guesses the server for you, and agents cannot do this step.

1. Stop the runners (`team stop --all` in each project) and the server. Back up `~/.agent-team` and,
   with Docker, the `agent-team-data` volume. Keep the backup private.
2. Upgrade the `team` command and the server, then start the server again. With Docker also fetch the
   new `compose.yaml`: the server moves from `http://127.0.0.1:5199` to `https://127.0.0.1:5199`.
3. With Docker, import the owner access from the deployment folder:
   `team admin import-compose --server https://127.0.0.1:5199`.
4. In each project folder, in your own terminal, name the server:

   ```bash
   team admin bind-credentials --server https://127.0.0.1:5199   # Docker
   team admin bind-credentials --server http://127.0.0.1:5199    # `team serve`
   ```

   It checks that this server accepts your saved credential, binds the project's credentials to it and
   updates `.team/config.json` and `.mcp.json`. Commit those two files if you share them. If `TEAM.md`
   shows the old address, update it too. Repeat step 4 in every agent worktree with its own
   `.team/config.json` or `.mcp.json`, even if the credentials are already bound.
5. If `AGENT_TEAM_SERVER` is set in your shell profile, change it to the new address. Check with
   `team status`, then run `team up` and reopen the agents that use MCP.

Old credentials now expire 30 days after the upgrade: run `team renew` before then (`team status`
warns you in the last week). After that, only the
[offline reset](SECURITY.md#admission-and-recovery) brings the human back. More in the
[upgrade and recovery checks](specs/004-network-and-phone/quickstart.md) and [security model](SECURITY.md).

### From source (contributors)

Requires the .NET 11 SDK; if it is missing, install it without root into `~/.dotnet`:

```bash
curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 11.0
export DOTNET_ROOT=$HOME/.dotnet
export PATH="$DOTNET_ROOT:$DOTNET_ROOT/tools:$PATH"   # add this to ~/.bashrc too
git clone https://github.com/f-mantua/agent-team.git && cd agent-team
./scripts/check.sh                # optional: build + all tests
./scripts/install-cli.sh          # team as a global dotnet tool
docker compose up -d --build      # or: the server image built from source
```

### If an agent is doing the installation

You can give an agent (e.g. Copilot CLI) the repo link and ask it to follow this section.
Keep in mind:

- **The server must never run inside an agent's session.** It serves every agent and must
  outlive each of them: if an agent starts `team serve` (even "in the background" with its CLI's
  tools), it dies when that session closes or is interrupted, and the whole team loses its
  connection. The agent checks with `team health`; if no server answers, it stops and asks the
  human to start one (`docker compose up -d`, or `team serve` in a dedicated terminal);
- CLIs read `.mcp.json` **at startup**: after `team init` in a project, close and reopen the
  agents in that folder to get the MCP tools. In the meantime everything also works with the
  `team` CLI alone.

## Usage in 2 minutes

```bash
# The server must be running (see Installation). With Docker, in every terminal you use:
export AGENT_TEAM_SERVER=https://127.0.0.1:5199   # not needed with `team serve`

cd ~/projects/shop
team init --name shop                       # creates .team/config.json, .mcp.json, TEAM.md
team watch                                  # in another terminal: see all the traffic
```

Enroll each agent once, with a single-use invitation (`team up` does this for you):

```bash
team invite dev-1 --role dev | team join dev-1 --role dev --cli claude --invite-stdin
team invite tester --role tester | team join tester --role tester --cli copilot --invite-stdin
```

Open the agents in the project folder, each in its own terminal, and tell each one:
*"Read TEAM.md. You are dev-1, role dev."* or *"… you are tester, role tester."*
To have the agents started for you instead, see [Start the team with `team up`](#start-the-team-with-team-up).

### First launch: approve the MCP server

`team init` writes `.mcp.json` with the `agent-team` server. CLIs load a project's MCP servers
only after a one-time approval:

- **Claude Code**: when started in the folder it asks you to approve `agent-team` (or
  `claude mcp list` shows it as *Pending approval*).
- **Copilot CLI**: the folder must be trusted: approve it at startup or add it to
  `trustedFolders` in `~/.copilot/config.json`.
- **Codex CLI** does not read `.mcp.json`: add the server once, with the `url` written in that file:
  `codex mcp add agent-team --url <url>`. It goes in your user settings, so use another name for each project.

With the Docker server, each CLI must also [trust its certificate](#2-the-server).

Without MCP, agents can still use the `team` CLI alone (every operation exists in both forms).

### Main commands

```bash
team invite dev-1 --role dev | team join dev-1 --role dev --cli copilot --invite-stdin
team --as dev-1 send tester "Login ready" --type handoff --ref branch:feat/login --ref commit:<sha>
team --as tester wait --until-message               # in the background: exits only when new messages arrive
team --as tester inbox --ack                         # read and acknowledge
team send dev-1 "logout first" --type directive      # you (human): priority order
team send @all "release at 6pm" --type directive     # broadcast: human and leads only
team task add "Login" --assign dev-1 ; team board    # task board (text)
team board --web                                     # task board in the browser (human only)
team task comment T-1 "Cover the empty ISBN case"    # comment on a task: the people on it are notified
team task comments T-1                               # list a task's comments
team contract publish auth-lib api.md                # shared signatures, subscribers get notified
team reserve "src/auth/**"                           # advisory file reservation
```

Full list: [`contracts/cli.md`](specs/001-team-messaging/contracts/cli.md) and the 002 additions in
[`specs/002-web-board/contracts/cli.md`](specs/002-web-board/contracts/cli.md).

### Task comments

`team task comment <T-n> "<text>"` (MCP `add_comment`, REST `POST tasks/{id}/comments`) attaches a
remark to a task. The assignee, the lead of the task's team and earlier commenters receive it as a
`comment` message in thread `task-<T-n>` (so a waiting agent is woken up); the human can comment from
the CLI or from the web board. `team task comments <T-n>` (MCP `list_comments`) lists them, oldest
first.

## Start the team with `team up`

Instead of opening one terminal per agent, describe the team once in `.team/agents.json` and let
`team up` run it. Each agent gets a **runner**, a small `team` process that waits for messages with
no model involved; when a message arrives it runs one turn of the agent's CLI (Claude Code,
Copilot CLI or Codex CLI, headless) on the agent's own session, then waits again. An idle team spends no tokens.

```json
{
  "version": 1,
  "defaults": { "permissions": "ask", "maxTurnsPerHour": 20 },
  "agents": [
    { "name": "architect", "role": "lead", "cli": "claude" },
    { "name": "dev-1",  "role": "dev",    "cli": "copilot", "workdir": "../shop-dev-1",
      "allow": ["shell(npm test)"] },
    { "name": "tester", "role": "tester", "cli": "claude",  "workdir": "../shop-tester",
      "permissions": "edits", "allow": ["Bash(npm test:*)"] }
  ]
}
```

```bash
team doctor                     # are the CLIs installed, recent enough, and can every agent start?
team up                         # start the runners (again: only the missing ones)
team runners                    # state of each runner: waiting, running, permission, attached, paused, failed
team logs tester -f             # what the agent is doing, one readable line per tool call
team attach tester              # open the agent's session yourself; the runner pauses until you leave
team stop --all                 # stop after the current turns (--now interrupts them)
```

- **Permissions**: `ask` (default) lets the agent do what `allow` lists; anything else becomes a
  question to you (`team answer <id> yes`, from any terminal). No answer in
  `permissionTimeoutMinutes` (default 15) means no. `edits` also allows file edits, `readonly`
  only reading, `trusted` everything (it needs `"acceptRisk": true` and is shown as a warning at
  every start). If `agents.json` gives an agent wider permissions than at its last start, `up` and
  `restart` show the change and ask you to confirm.
- **Working folders**: agents writing in parallel need one git worktree each (`workdir`).
- **Old `TEAM.md`**: `team init` writes it once and nothing updates it. `team doctor` and `team up`
  warn for each agent whose copy comes from an older template than the installed one, or has no
  version line (written before this check), and for each agent whose folder has no readable `TEAM.md`;
  the agents start all the same. Update the copy by hand from
  the [template](src/AgentTeam.Cli/Templates/TEAM.md), version line included; your own text can stay.
- **Known limits**: on Windows a CLI installed only as a batch launcher (`claude.cmd`,
  `copilot.bat`, e.g. npm's shims) is not supported (`team doctor` says so): install the native
  executable. On Linux and macOS turns and `team attach` need `setsid` (util-linux) or, failing
  that, `perl` (installed on macOS); `team doctor` shows which one (`process isolation`).
- **Copilot**: `team up` installs a permission hook in `~/.copilot/hooks/agent-team.json`; it does
  nothing in Copilot sessions not started by a runner.
- **Codex**: `"cli": "codex"` runs `codex exec` (Codex CLI 0.178 or newer, `codex login` first).
  `model` and `reasoningEffort` (Codex only) pick the model and its effort, e.g. a fast model at
  `medium` for a tester and the most capable one at `high` for a reviewer. Codex chooses the session
  id itself; the runner stores it after the first turn and resumes it for the next messages. To
  move an agent from `claude` to `codex`, change `cli` and run `team restart <name>`: it starts a
  new session. Codex runs headless and never asks: the profile is its sandbox. Codex agents need
  `"permissions": "edits"` (write in the working folder **with network access on**, a widening
  compared with Claude, so that `team` can reach the server) or `trusted` (no sandbox). `ask` and
  `readonly` are refused at `team doctor` / `team up` (field `permissions`): in Codex's read-only
  sandbox there is no network, so the agent could not reach the team server.
  `allow` is ignored, and `deny` is refused too: Codex cannot enforce it.
- **Your subscriptions**: the runners start your own, unmodified `claude`, `copilot` and `codex` with your
  own login, on your computer; Agent Team never reads or stores their credentials. Consumer plans
  are sized for ordinary individual use: a team working unattended can use far more, so keep
  `maxTurnsPerHour` low, and use API keys or a business plan for heavy or shared use (see the
  providers' terms: [Claude Code](https://code.claude.com/docs/en/legal-and-compliance),
  [Copilot CLI](https://docs.github.com/en/copilot/how-tos/copilot-cli/automate-copilot-cli/run-cli-programmatically)).
- **Costs**: the cost in `team logs` and `team runners` (`est. API cost $0.18`) is the CLI's estimate
  at API prices, not a charge: with a subscription login you pay nothing extra.

Details: [`specs/005-agent-autostart/`](specs/005-agent-autostart/) (contracts for `agents.json`,
the runner, the adapters and `team permit`).

### Let the lead answer permission requests (in progress)

By default every permission question goes to you. With delegation on, the lead of the agent's team
answers the ordinary ones, and you keep the sensitive ones: pushes, deletions outside the working
folder, secrets, network access and wider permissions. Requests that cannot be read with certainty,
the lead's own requests and those the lead does not answer in time also come to you. It is off unless
you add it to `.team/agents.json`:

```json
"defaults": { "permissions": "ask", "delegation": { "lead": true } }
```

Codex agents cannot ask during a turn: give them `"delegation": { "lead": false }`.
`team permission list` shows the requests; `approve`, `deny` and `block` answer them. The `autopilot` route described in the
[specification](specs/010-permission-delegation/) is not finished yet.

### Runner usage and budgets

Use `team runners` or the Agents view of the web board to compare today's usage (UTC)
and turns in the last hour. Claude costs are estimates derived from session totals.
Codex reports tokens only. Cache reads count toward tokens. Claude context is the last main assistant
request's input including cache reads and writes. Partial totals include just the measured turns.

Add optional fields to an agent in `.team/agents.json`, for example
`"usageLimits": {"tokensPerHour": 500000, "usdPerDay": 20}, "rotateAbove": 100000`.
Also supported are `tokensPerDay` and `usdPerHour`. Use token budgets for Claude or
Codex and USD budgets for Claude. Review changes at `team up` or `team restart <name>`.
The current turn may overshoot. Subsequent turns pause until all caps clear at the
next UTC hour or day. A missing required count also pauses work. Check the human
inbox for the cause. The approved policy and usage survive session changes.

Use `team restart <name> --new-session` to retire a long session.
A reset never starts a model turn. `team runners` counts resets since midnight UTC.

`rotateAbove` retires a session when its measured context exceeds the configured
token count and the runner is idle. To start fresh after a long break, add
`"freshAfterIdleMinutes": 60` to an individual agent and review the change at
`team up` or `team restart <name>`. Omit it to disable this rule. Before starting
the next turn, the runner checks for **more than** 60 minutes since the last turn
ended or the human exited `team attach`, whichever happened later. Time spent
waiting for a usage limit to clear counts as idle. Wake rules stay the same.
Killing `team attach` or closing its terminal can leave the exit time unrecorded.
The fresh turn gets the message and a short brief with active tasks,
branch and commit references, the latest handoff in each task’s numbered or
comment thread and unacknowledged work. Long entries are shortened.
Check the inbox and task board for full details.

Choose a threshold at least as long as the [Claude Code prompt cache lifetime](https://code.claude.com/docs/en/prompt-caching)
so the runner can reuse warm context. The main conversation in print mode
(`claude -p`) normally requests one hour within included subscription usage,
and five minutes for API, cloud or extra usage. Settings can override this.
Check the `ephemeral_1h_input_tokens` and `ephemeral_5m_input_tokens` counters
under `usage.cache_creation` for actual writes. Use 60 minutes if unsure.

Claude's five-hour limit pauses all Claude
runners in the project until reset. If the time is unclear, verify the allowance first
and run `team --as human restart <name> --clear-claude-limit` interactively.

For a copy that needs no turn, use `team send <name> "FYI" --type info --no-wake`.
The recipient must have connected with an upgraded managed runner since server startup.
The update remains available through ordinary inbox and manual wait.

## Team console

```bash
team console                    # in a project folder: that project; elsewhere: all your projects
team console --add ~/work/shop  # register a project without opening the UI
```

A terminal UI for you (never for an agent: it is refused inside an agent session). The overview lists
every project you used on this machine, its agents and their states, and on top the **permission
questions** waiting for you, oldest first: `y` / `n` answers the selected one. Open a project with `1`-`9`
or `p`: on the left its agents (state, current task, CLI) and the **For you** box with the permission
questions; on the right what the selected agent is doing, live: messages it got, commands, edited files,
test results, permissions. The board is on the web (`team board --web`).

| Key | Action |
|---|---|
| `1`-`9` | overview: open a project; in a project: select an agent |
| `Tab` `↑` `↓` | next agent; select an agent, a question, a message or a line |
| `y` / `n` | answer the first question of **For you**, whichever agent is selected (overview: the selected question); ignored for a moment when the question is new. When the request is cut, `y` first opens it whole: approve it there |
| `v` | open that question's whole request; `y` / `n` answer it there |
| `Enter` | open the message marked `[↵]` or the selected line, else the agent; it never attaches |
| `l` / `r` | the agent's activity over the full width (last turn, estimated cost `≈$`, queued messages) / raw JSON lines |
| `a` | attach to the agent's CLI (asks before interrupting a turn); the console comes back when you leave |
| `s` `x` `X` `R` | start, stop, stop now (asks), restart the selected agent |
| `m` `d` `t` | send a message, a directive, add a task (forms) |
| `f` | the project's message feed, and back |
| `A` | add an agent from a profile: git worktree, `agents.json` entry, runner, starting prompt (you confirm what it gets; `edits` and `trusted` need an explicit grant) |
| `P` | manage your own agent profiles (`dev`, `tester`, `reviewer`, `lead` are built in) |
| `F` | overview: forget a project whose folder is gone (credentials are kept) |
| `:` | palette: any `team` command, as you, in the selected project |
| `o` `p` `Esc` `?` `q` | overview, next project, back, help, quit |

Every action runs the same code as the `team` command of the same name. Below 100 columns the agents
shrink to number, dot and name; below 80 the panes stack in one column; below 40×10 the console only
says the terminal is too small. Text from agents, logs and permission files is shown escaped. Details: [`specs/006-team-console/`](specs/006-team-console/).

## Web board

```bash
team board --web              # creates a board link, prints it and opens it in your browser
team board --web --no-open    # only print the link (e.g. to open it on another browser)
team board --web --answer     # also answer the agents' questions and permission requests
team board --web --write      # manage tasks, comment, send messages or urgent directives, answer questions between agents
team board --web --revoke     # revoke every board link of the project
```

With a write link, open an agent and choose **Message agent**, or use **Send to agents** to
select one or more agents, a team, or everyone. **Message** is the default and lets agents
finish their current work. For a waiting agent with a runner, it starts a turn and uses tokens.
Choose **Urgent directive** to take priority over current work. Preview the recipients and
message before sending.

On WSL, opening the browser automatically passes the board URL and its token to the Windows
launcher. Anyone who can inspect its process arguments may see the token. Use
`team board --web --no-open` and paste the link into your browser to avoid that exposure.

Run it as the human in the project folder (agents get `human_only`). The link carries a revocable
board token in the URL fragment: treat it as a password. With the default server it works only on
this machine; for a phone see [Private phone access](#private-phone-access). The page updates live
(server-sent events, resuming after a server restart) and shows:

- **Kanban**: one column per status (todo, doing, review, blocked, done); cards with number, title,
  assignee, time in status, blocked reason, open dependencies and comment count; filters by team,
  assignee and "hide done".
- **Questions**: the open questions and permission requests for you; answer them with an `--answer` link.
- **Agents**: every agent with role, CLI, status (idle, busy, waiting, offline), current tasks,
  reservations and unread messages; agents that need attention (offline, or unread messages while
  not waiting) are highlighted. Open an agent to follow its runner's log live.
- **Feed**: all the project's messages, newest first, filterable by agent, thread and type, with
  older pages on demand.
- **Task detail**: click a card for description, history, related messages and comments, and add a
  comment as the human (`--write` link).

Opening the board never marks messages as read for the agents. The plain link is read-only.

## Protocol rules in brief

- Immutable messages, *at-least-once* delivery: a message stays in the `inbox` until you
  acknowledge it (`ack`). `wait` wakes up only for new messages.
- The human's `directive` messages come before everything else.
- The human can answer a question between agents with `team answer <id> "<answer>"`, for example when the agent that was
  asked is offline. The first decision counts: a later answer from that agent is refused and shows the human's.
- Every agent can write to individual agents, to its own lead, to `human` and to its own team;
  `@all` and other teams are reserved for `human` and leads.
- Projects are isolated: agents with the same name in different projects never see each other.

## Development

```bash
./scripts/check.sh            # build -warnaserror + all tests (unit, contract, parity, end-to-end)
./scripts/check.sh --browser  # also the web board's browser tests (Playwright + headless Chromium)
./scripts/check.sh --dist     # also publishes this platform's self-contained executable and runs it
./scripts/check.sh --docker   # also builds the Docker image and runs it
```

Releases: pushing a tag `vX.Y.Z` runs `.github/workflows/release.yml` (tests, five executables +
`SHA256SUMS` on the GitHub release, multi-arch image on GHCR). The first time, make the GHCR
package public in its settings. Workflows use Actions pinned by commit SHA; Dependabot
(`.github/dependabot.yml`) proposes weekly updates of Actions, NuGet packages and base images.

Browser tests (`tests/AgentTeam.Board.Tests`) are reported as skipped by the default run.
`--browser` installs Playwright's Chromium once and makes a browser that cannot start a failure.
The script runs the tests in phases, because load disturbs timing tests: all suites together, then the
wake-up test with 20 agents (`LoadTests`), then with `--browser` the browser tests. Every phase runs even
if an earlier one fails, and the last lines have the result of each.
On Linux/WSL Chromium also needs a few system libraries:

```bash
sudo apt install libxcomposite1 libxdamage1 libxrandr2   # or: npx playwright install-deps chromium
./scripts/check.sh --browser
```

The project follows spec-driven development (Spec Kit) and strict TDD: see
[`.specify/memory/constitution.md`](.specify/memory/constitution.md).

## License

MIT, see [`LICENSE`](LICENSE).
