# Validation after implementation

Use .NET 11, installed Playwright browsers, disposable data and a test project. Run `dotnet build AgentTeam.slnx` and `dotnet test AgentTeam.slnx`. Use the resulting CLI as `team` outside agent sessions.

1. Start `team serve` offline. Verify local init and runner startup. Stop it and verify `team serve --host 0.0.0.0` fails before binding. Repeat with network mode missing its certificate.
2. On an isolated test network set HOST to a phone-resolvable tailnet or HTTPS name, ADDRESS to its interface IP and CERT and KEY to trusted certificate and key paths. Run `team serve --network --host "$ADDRESS" --origin "https://$HOST:5199" --cert "$CERT" --key "$KEY"`. Configure the local CLI for that HTTPS origin and owner file. Run `team init --name phone` in an empty directory.
3. Run `team invite dev-1 --role dev`. In a separate client for this project, use `team join dev-1 --role dev --invite-stdin` and enter the invitation privately. Verify replay fails. Ask human a question from that agent.
4. Scan `team board --web --qr` then `team board --web --qr --answer`. Verify SC-001 and read-only separation. Repeat with write alone, create, assign and move a task, cancel then confirm a directive. Check SC-002 in another tab.
5. Use `team sessions`, then `team revoke ID` for one device. Verify SC-004 on both tabs. Run the automated race, expiry, renewal and quota tests for SC-003/004. Never save QR screenshots in test reports.
