# Agent Team

A protocol and tooling that let AI agents running in different CLIs (GitHub Copilot CLI, Claude
Code, …) work like a real team: tech lead, devs, testers, multiple teams. Each session stays a
normal interactive session; messages go through a local server.

- **Server** (`team serve`): REST API + MCP server, a single SQLite database per instance holding
  multiple isolated projects (`~/.agent-team/team.db`).
- **CLI** `team`: for the human and for agents (above all `team wait` in the background, to wake up
  when a message arrives).
- **MCP**: 26 native tools for agents (`join`, `send_message`, `read_inbox`, `claim_task`,
  `add_comment`, …).
- **Web board** (`team board --web`): a live, read-mostly page for the human with the kanban, the
  team and the message feed.

Protocol specification: [`docs/protocol/v1.md`](docs/protocol/v1.md) (version 1.1). Specs, plans
and contracts: [`specs/001-team-messaging/`](specs/001-team-messaging/) and
[`specs/002-web-board/`](specs/002-web-board/). Roadmap: [`ROADMAP.md`](ROADMAP.md).

## Installation

Requires the .NET 10 SDK (Linux, macOS or WSL). If it is missing, install it without root
privileges into `~/.dotnet`:

```bash
curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 10.0
export DOTNET_ROOT=$HOME/.dotnet
export PATH="$DOTNET_ROOT:$DOTNET_ROOT/tools:$PATH"   # add this to ~/.bashrc too
```

Then clone the repo and install the `team` CLI as a global dotnet tool:

```bash
git clone https://github.com/f-mantua/agent-team.git
cd agent-team
./scripts/check.sh                # optional: build + all tests
./scripts/install-cli.sh          # dotnet pack + dotnet tool update -g AgentTeam.Cli
team --help
```

### If an agent is doing the installation

You can give an agent (e.g. Copilot CLI) the repo link and ask it to follow this section.
Keep in mind:

- **`team serve` must never run inside an agent's session.** The server serves every agent and
  must outlive each of them: if an agent starts it (even "in the background" with its CLI's
  tools), it dies when that session closes or is interrupted, and the whole team loses its
  connection. The agent must stop after installing and ask the human to run `team serve` in a
  dedicated terminal; then it can verify with `team status`;
- CLIs read `.mcp.json` **at startup**: after `team init` in a project, close and reopen the
  agents in that folder to get the MCP tools. In the meantime everything also works with the
  `team` CLI alone.

## Usage in 2 minutes

```bash
team serve                                  # in a dedicated terminal, NEVER inside an agent (port 5199)

cd ~/projects/shop
team init --name shop                       # creates .team/config.json, .mcp.json, TEAM.md
team watch                                  # in another terminal: see all the traffic
```

Open the agents in the project folder, each in its own terminal, and tell each one:
*"Read TEAM.md. You are dev-1, role dev."* or *"… you are tester, role tester."*

### First launch: approve the MCP server

`team init` writes `.mcp.json` with the `agent-team` server. CLIs load a project's MCP servers
only after a one-time approval:

- **Claude Code**: when started in the folder it asks you to approve `agent-team` (or
  `claude mcp list` shows it as *Pending approval*).
- **Copilot CLI**: the folder must be trusted: approve it at startup or add it to
  `trustedFolders` in `~/.copilot/config.json`.

Without MCP, agents can still use the `team` CLI alone (every operation exists in both forms).

### Main commands

```bash
team join dev-1 --role dev --cli copilot             # the agent joins the team
team --as dev-1 send tester "Login ready" --type handoff --ref branch:feat/login:pushed
team --as tester wait --timeout 600                  # in the background: exits when new messages arrive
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

## Web board

```bash
team board --web              # creates a board link, prints it and opens it in your browser
team board --web --no-open    # only print the link (e.g. to open it on another browser)
team board --web --revoke     # revoke every board link of the project
```

Run it as the human in the project folder (agents get `human_only`). The link carries a revocable
board token in the URL fragment and works only on this machine (`127.0.0.1`). The page updates live
(server-sent events, resuming after a server restart) and shows:

- **Kanban**: one column per status (todo, doing, review, blocked, done); cards with number, title,
  assignee, time in status, blocked reason, open dependencies and comment count; filters by team,
  assignee and "hide done".
- **Team**: every agent with role, CLI, status (idle, busy, waiting, offline), current tasks,
  reservations and unread messages; agents that need attention (offline, or unread messages while
  not waiting) are highlighted.
- **Feed**: all the project's messages, newest first, filterable by agent, thread and type, with
  older pages on demand.
- **Task detail**: click a card for description, history, related messages and comments, and add a
  comment as the human.

Opening the board never marks messages as read for the agents. Write actions other than comments
(creating, assigning or moving tasks, directives) stay in the CLI for now.

## Protocol rules in brief

- Immutable messages, *at-least-once* delivery: a message stays in the `inbox` until you
  acknowledge it (`ack`). `wait` wakes up only for new messages.
- The human's `directive` messages come before everything else.
- Every agent can write to individual agents, to its own lead, to `human` and to its own team;
  `@all` and other teams are reserved for `human` and leads.
- Projects are isolated: agents with the same name in different projects never see each other.

## Development

```bash
./scripts/check.sh            # build -warnaserror + all tests (unit, contract, parity, end-to-end)
./scripts/check.sh --browser  # also the web board's browser tests (Playwright + headless Chromium)
```

Browser tests (`tests/AgentTeam.Board.Tests`) are reported as skipped by the default run.
`--browser` installs Playwright's Chromium once and makes a browser that cannot start a failure.
On Linux/WSL Chromium also needs a few system libraries:

```bash
sudo apt install libxcomposite1 libxdamage1 libxrandr2   # or: npx playwright install-deps chromium
./scripts/check.sh --browser
```

The project follows spec-driven development (Spec Kit) and strict TDD: see
[`.specify/memory/constitution.md`](.specify/memory/constitution.md).

## License

MIT, see [`LICENSE`](LICENSE).
