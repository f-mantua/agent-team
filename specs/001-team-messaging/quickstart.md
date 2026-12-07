# Quickstart / Validation: Team Messaging v1

Guide to verify the feature end to end. Command and endpoint details: `contracts/`.

## Prerequisites
- .NET SDK 11 (`dotnet --version` → 11.0.x), GitHub Copilot CLI, Claude Code (for SC-005).
- `agent-team` repo cloned.

## 1. Build, test, install
```bash
dotnet build -warnaserror
dotnet test                                  # unit + contract + isolation + e2e
dotnet pack src/AgentTeam.Cli -o ./nupkg
dotnet tool install -g AgentTeam.Cli --add-source ./nupkg
team --version
```
If .NET is installed in `~/.dotnet` (not system-wide), the global tool requires
`export DOTNET_ROOT=$HOME/.dotnet` and `~/.dotnet/tools` in the `PATH`.
Expected: build with no warnings, all tests green.

## 2. Start the server and two projects (US8, SC-009, SC-010)
```bash
team serve                                   # dedicated terminal
mkdir -p /tmp/p1 /tmp/p2
cd /tmp/p1 && team init --name shop          # < 1 minute, creates .team/config.json, .mcp.json, TEAM.md
cd /tmp/p2 && team init --name shop          # expected: project_name_conflict error with a suggestion
cd /tmp/p2 && team init --name app
team projects                                # expected: shop, app with different IDs
```

## 3. Dev ↔ tester scenario, CLI only (US1, SC-002)
```bash
cd /tmp/p1
team join dev-1 --role dev --cli copilot
team join tester --role tester --cli claude
team --as tester wait --timeout 60 &         # tester waiting in the background
team --as dev-1 send tester "Login ready" --type handoff --thread login --ref branch:feat/login:pushed
# expected: the wait ends within 2 s and prints the message (exit 0)
team --as tester send dev-1 "empty password not validated" --type bug --thread login
team --as dev-1 inbox                        # expected: the bug
team --as dev-1 ack --all
team thread login                            # expected: 2 messages in order
```
Isolation: in `/tmp/p2` `team join tester --role tester` and `team --as tester inbox` → empty.

## 4. Human (US2)
```bash
team watch                                   # dedicated terminal: sees everything within 2 s
team send dev-1 "logout first" --type directive
team --as dev-1 inbox                        # expected: the directive comes first
team ask tester "how far along are you?" --wait 60 &
team --as tester inbox ; team --as tester answer <questionId> "tests at 50%"
# expected: the ask command prints the answer
```

## 5. Task board, contracts, reservations (US4, US5, US6)
```bash
team join tl --role lead && team team lead default tl                # set the lead of the default team
team --as tl task add "Implement login" --assign dev-1   # expected: dev-1 receives a task message
team --as tl task add "Logout"
team --as dev-1 task claim T-2 & team --as tester task claim T-2     # expected: only one wins
team --as dev-1 task move T-1 blocked --reason "API missing"         # expected: tl (lead) notified
echo "login(user, pwd): Token" > /tmp/auth.md
team --as tester contract subscribe auth-lib
team --as dev-1 contract publish auth-lib /tmp/auth.md               # v1
team --as dev-1 contract publish auth-lib /tmp/auth.md --summary "v2" # tester notified
team --as dev-1 reserve "src/auth/**"
team --as tester reserve src/auth/login.cs                           # expected: reservation_conflict
```

## 6. Multiple teams (US7)
```bash
team team create frontend
team join fe-1 --role dev --team frontend
team --as dev-1 send @frontend "signatures published"   # expected: frontend members only
```

## 7. Restart (SC-003)
Stop `team serve` during scenario 3 (an open `wait` → ends with a recoverable error),
restart, `team --as tester inbox`: expected no lost message, task or contract.

## 8. Real agents (US3, SC-004, SC-005)
1. In `/tmp/p1` open Copilot CLI: it must see the `agent-team` MCP server from `.mcp.json`.
   Prompt: "Read TEAM.md. You are dev-1, role dev." → the agent calls `join` and starts
   `team wait` in the background.
2. In another terminal open Claude Code in the same folder: "Read TEAM.md. You are tester."
3. From the human's terminal: `team send dev-1 "create hello.txt and hand it to the tester" --type directive`.
4. Expected: dev-1 creates the file, sends a handoff; the tester wakes up, verifies, replies; the
   human sees everything in `team watch`. Step into one of the sessions and ask a question: the
   agent answers and then resumes waiting.
