# Contract: `projects.json` (known projects)

`<DataDirectory>/projects.json`, owner-only (`600`), written like `credentials.json`: exclusive lock
file `projects.json.lock` (10 s), read-modify-write, unique temp file created owner-only, atomic
rename. Never committed anywhere; holds no secrets.

```json
{
  "version": 1,
  "projects": [
    { "projectId": "01M98…", "name": "agent-team", "folder": "/home/me/agent-team",
      "server": "http://127.0.0.1:5199", "lastSeenAt": "2026-12-15T10:00:00Z" }
  ]
}
```

- Key `projectId`; one entry per project (a later write from another folder replaces `folder`:
  the last place the human used wins).
- Unknown properties ignored on read (forward compatibility); a file that does not parse is
  renamed `projects.json.bad-<UTC>` and treated as empty, with a warning line in the console.
- Listed by the console only when `credentials.json` holds a `human` token for `projectId`.
- **Discovery** (first run of `team console` when the file is missing): for each
  `runners/<projectId>/<agent>/` with a `human` token for `projectId`, read `agent.json`
  (`serverUrl`) and `state.json` (`grantedPermissions.workdir`), walk up from the workdir to a
  `.team/config.json` whose `projectId` matches; add it. Nothing found → empty list with the hint
  "Open the console in a project folder or use `team console --add <folder>`."

API (`src/AgentTeam.Cli/Config/KnownProjects.cs`): `Upsert(ProjectConfig, string root)`,
`Forget(string projectId)`, `List() → IReadOnlyList<KnownProject>` (filtered by human tokens),
`Discover(RunnerFilesRoot)`.
