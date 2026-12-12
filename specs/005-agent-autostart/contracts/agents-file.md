# Contract: `.team/agents.json`

Next to `.team/config.json`, found the same way (walking up from the current folder).
Committable: no secrets. camelCase JSON, unknown properties rejected (typos must not be silent).

```json
{
  "version": 1,
  "defaults": {
    "permissions": "ask",
    "maxTurnsPerHour": 20,
    "permissionTimeoutMinutes": 15,
    "turnTimeoutMinutes": 60
  },
  "agents": [
    { "name": "architect", "role": "lead",   "cli": "claude", "model": "opus" },
    { "name": "be-dev",    "role": "dev",    "cli": "claude", "workdir": "../agent-team-be" },
    { "name": "fe-dev",    "role": "dev",    "cli": "copilot", "workdir": "../agent-team-fe",
      "allow": ["shell(dotnet build:*)", "shell(dotnet test:*)"] },
    { "name": "tester",    "role": "tester", "cli": "claude", "workdir": "../agent-team-test",
      "permissions": "edits", "allow": ["Bash(./scripts/check.sh:*)"] }
  ]
}
```

## Fields

| Field | Type | Default | Rule |
|---|---|---|---|
| `version` | int | required | must be `1` |
| `defaults.permissions` | `ask` \| `edits` \| `readonly` \| `trusted` | `ask` | |
| `defaults.maxTurnsPerHour` | int 1–600 | 20 | |
| `defaults.permissionTimeoutMinutes` | int 1–120 | 15 | |
| `defaults.turnTimeoutMinutes` | int 1–720 | 60 | |
| `agents` | array, ≥ 1 | required | names unique |
| `agents[].name` | string | required | same rules as `join` (`Names`), not `all`/`human`/`lead` |
| `agents[].role` | string | required | same rules as `join` |
| `agents[].team` | string | `default` | must exist on the server at `up` (else that agent fails) |
| `agents[].cli` | `claude` \| `copilot` | required | |
| `agents[].model` | string | CLI default | passed as `--model` |
| `agents[].workdir` | path | the project root (folder holding `.team/`) | relative to the project root; must exist. Links are resolved before `..` (as the OS does): the CLI runs where the path really leads, and that folder is what the wider-permissions check compares (PR #14) |
| `agents[].permissions` | profile | `defaults.permissions` | |
| `agents[].allow` / `deny` | string[] | `[]` | CLI syntax, passed verbatim |
| `agents[].acceptRisk` | bool | `false` | required `true` for `trusted` |
| `agents[].maxTurnsPerHour`, `permissionTimeoutMinutes`, `turnTimeoutMinutes` | int | from `defaults` | |

## Errors

Any violation → `validation_error` (exit 2), nothing started, `details.field` = JSON path
(`agents[2].cli`, `defaults.maxTurnsPerHour`), message names the file. Missing file →
`validation_error` with a hint to create it (example printed).

## C# model (owned by be-dev: `src/AgentTeam.Cli/Runner/AgentsFile.cs`)

`AgentsFile.Load(string projectRoot) → IReadOnlyList<AgentSpec>` with defaults applied.
`AgentSpec` is defined in `Runner/Contracts.cs` (Phase 0).
