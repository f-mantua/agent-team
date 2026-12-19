# Contract: agent profiles

## Built-in (`src/AgentTeam.Cli/Templates/profiles.json`, embedded, read-only)

| Name | Role | CLI | Permissions | allow | Starting prompt (summary) |
|---|---|---|---|---|---|
| `dev` | dev | claude | `edits` | `Bash(dotnet build:*)`, `Bash(dotnet test:*)`, `Bash(git status:*)`, `Bash(git diff:*)`, `Bash(git add:*)`, `Bash(git commit:*)` | join, read TEAM.md, wait for a task from the lead |
| `tester` | tester | claude | `edits` | `Bash(./scripts/check.sh:*)`, `Bash(dotnet test:*)`, git read-only | join, verify handoffs, report bugs as messages |
| `reviewer` | reviewer | claude | `readonly` | git read-only | join, review the branches named in messages, never edit |
| `lead` | lead | claude | `ask` | — | join, plan with the human, split tasks, never push |

Limits use `agents.json` defaults. Exact prompts live in the resource file and are covered by a
snapshot test. "git read-only" = `Bash(git status:*)`, `Bash(git diff:*)`, `Bash(git log:*)`,
`Bash(git show:*)`.

## Custom (`<DataDirectory>/profiles.json`, owner-only, written like `projects.json`)

```json
{
  "version": 1,
  "profiles": [
    { "name": "copilot-dev", "description": "Copilot developer",
      "role": "dev", "cli": "copilot", "permissions": "edits",
      "allow": ["shell(dotnet build:*)"], "deny": [], "acceptRisk": false,
      "maxTurnsPerHour": 10, "startingPrompt": "Join the team as …" }
  ]
}
```

Validation: every field as in `agents.json` (contracts 005 agents-file.md), `name` matches the
`Names` rules and is not a built-in name, `description` ≤ 200 chars, `startingPrompt` 1–8 KiB,
`trusted` requires `acceptRisk: true`. Invalid file → profiles from it not offered, error shown.

## Adding an agent

Inputs: profile, agent name, folder (default `<projectRoot>/../<projectFolderName>-<name>`, or an
existing folder the human picks), base ref (default `HEAD`). The confirmation dialog shows: role,
CLI, model, permissions, allow/deny, limits, folder, branch `agent/<name>`, starting prompt, and —
for `edits`/`trusted` — an explicit checkbox "I grant these permissions" (FR-015). Steps and failure
report: data-model.md "Add agent". The `agents.json` entry has `workdir` relative to the project
root.
