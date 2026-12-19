# Validation after implementation

With the pinned .NET SDK, run `dotnet restore AgentTeam.slnx`, then `dotnet build AgentTeam.slnx --no-restore` and `dotnet test AgentTeam.slnx --no-build`. Use the RunnerUsage E2E fixture with temporary SQLite, FakeCli, a fake clock and two Claude agents plus Codex. No live credentials.

1. Replay $2 then $5, duplicate the finish and add Codex. Compare runners JSON and board against the [contract](contracts/usage.md). Expect $5 partial.
2. Inject a five-hour failure, restart one runner and advance across reset. Only Codex runs before reset. Unacked work resumes once. Repeat with invalid time and manual clearance.
3. Set tokensPerHour to 100. Feed 90 then 15. Expect one notice and no third launch before the next UTC hour.
4. Exercise fresh restart and idle rotation with a pending task. Verify distinct session IDs and unchanged budget history.
5. Queue 500 quiet info messages and one directive. Expect one actionable turn, directive first and all quiet items readable.
