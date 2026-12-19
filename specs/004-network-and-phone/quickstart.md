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
