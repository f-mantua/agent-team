# Validation after implementation

Use .NET 11, installed Playwright browsers, disposable data and a test project. Run `dotnet build AgentTeam.slnx` and `dotnet test AgentTeam.slnx`. Use the resulting CLI as `team` outside agent sessions.

1. Start `team serve` offline. Verify local init and runner startup. Stop it and verify `team serve --host 0.0.0.0` fails before binding. Repeat with network mode missing its certificate.
2. On an isolated test network set HOST to a phone-resolvable tailnet or HTTPS name, ADDRESS to its interface IP and CERT and KEY to trusted certificate and key paths. Run `team serve --network --host "$ADDRESS" --origin "https://$HOST:5199" --cert "$CERT" --key "$KEY"`. Configure the local CLI for that HTTPS origin and owner file. Run `team init --name phone` in an empty directory.
3. Run `team invite dev-1 --role dev`. In a separate client for this project, use `team join dev-1 --role dev --invite-stdin` and enter the invitation privately. Verify replay fails. Ask human a question from that agent.
4. Scan `team board --web --qr` then `team board --web --qr --answer`. Verify SC-001 and read-only separation. Repeat with write alone, create, assign and move a task, cancel then confirm a directive. Check SC-002 in another tab.
5. Use `team sessions`, then `team revoke ID` for one device. Verify SC-004 on both tabs. Run the automated race, expiry, renewal and quota tests for SC-003/004. Never save QR screenshots in test reports.

## Upgrade and local deployment gates

- With 009 migration 0005 applied, upgrade to 0006. Disable v1. Load and switch projects, stream and answer. Run a managed agent from a worktree without config. Verify no project listing. Change the repository server to a second test origin and verify refusal before any credential leaves.
- From the trusted deployment directory run `docker compose up -d --build` with a disposable volume. Verify healthy TLS and host loopback publication. Run `team admin import-compose --server https://127.0.0.1:5199` as owner. Verify private file permissions, no printed secret and successful init using that origin. Restart and repeat with a custom published port and explicit owner import. Check that an unapproved certificate change fails.
- Read comments with a default link. Confirm read and answer cannot submit. Post with write access. Reassign from two tabs displaying the same version. Expect one success, one 409 and a refresh showing the winning assignment with one history entry.

## Disposable upgrade fixture

Use an isolated owner account and a fresh directory, outside a managed agent. With the old server stopped, back up the entire private data directory (including SQLite sidecars), CLI credentials and matching binaries together. Keep the backup private. For example, on Unix:

```sh
umask 077
export AGENT_TEAM_HOME="$(mktemp -d)"
export AGENT_TEAM_SERVER=http://127.0.0.1:5199
# Populate with the 009 fixture and stop it before taking the snapshot.
cp -a "$AGENT_TEAM_HOME" "$AGENT_TEAM_HOME.backup"
team serve --data-dir "$AGENT_TEAM_HOME"
```

In the fixture's project folder run `team admin bind-credentials --server "$AGENT_TEAM_SERVER"`: before it every command must refuse the old credentials, after it `team status` and `team renew` work. Then stop the server, run `team admin reset-human --server "$AGENT_TEAM_SERVER"`, start it again and check that `team status` works with the new credential.

In another owner terminal with the same environment, run `team projects`, then `team init --name local-check` in a fresh folder. Check the managed worktree with its project ID and no config. For recovery stop all clients and the server, restore the matching backup into a new private directory and point the old binaries there. Do not mix database versions or reuse credentials from the failed upgrade. Keep restored systems offline until credentials issued since the snapshot have been reconciled.

For Compose use a fresh project name (`export COMPOSE_PROJECT_NAME=networkfixture`) and `export AGENT_TEAM_PORT=55199`. Follow the Compose gate above with `https://127.0.0.1:55199` as both AGENT_TEAM_SERVER and import origin. Verify `docker compose ps` shows only loopback publication. Stop the fixture with `docker compose stop`.

## Verification record, 2026-12-23

The .NET 11 solution built with zero warnings and errors. The test executables passed in
successive runs across the review fixes. Counts were 354 Core, 61 SQLite, 239 Server,
1,573 CLI, 98 E2E and 104 Chromium board tests. The distribution suite passed 27 tests
including Linux single-file publish, startup, init and embedded board. Five Docker tests
could not start because Buildx could not write its activity file in the sandbox.
Compose configuration resolved port 55199 to host 127.0.0.1 with the matching HTTPS origin.
Live container startup, import, persistence and certificate replacement still need verification.

- SC-001 passed six-view portrait checks at 360 and 390 CSS pixels, question tests,
  loopback TLS and independent QR decoding. Physical phone timing and tailnet connectivity remain unmeasured.
- SC-002 passed two-viewer delivery within two seconds for ten paired create taps, assignment
  and move controls, stale assignment refresh, directive preview, cancellation and delivery.
- SC-003 passed twenty concurrent redemptions, authenticated resume and scope checks.
- SC-004 passed quota, rotation, expiry, grouped revocation, open wait and stream checks.
  Task notifications reserve capacity before mutation. A concurrent losing update can consume
  a reserved slot until the rolling minute ends.

Constitution review covered I–III through the v2 contract, shared Core services and CLI/MCP
adapters, IV through failing regression tests before fixes, V–VI through loopback defaults,
SQLite upgrade and restart tests, and VII through human-only provisioning and explicit grants.
Keep the physical phone and live Docker checks open before release.
