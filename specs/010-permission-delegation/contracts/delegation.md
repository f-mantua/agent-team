# Contract: permission delegation (proposal)

Extends [permit.md](../../005-agent-autostart/contracts/permit.md) and
[agents-file.md](../../005-agent-autostart/contracts/agents-file.md). With delegation and autopilot
off, both stay as they are. Nothing here is built yet. Points marked **to verify** need a check
against the real CLI during planning.

## 1. Settings in `.team/agents.json`

```json
{
  "version": 1,
  "defaults": {
    "delegation": {
      "lead": true,
      "autopilot": true,
      "leadTimeoutMinutes": 5,
      "undoSeconds": 30,
      "commands": ["dotnet build", "dotnet test", "./scripts/check.sh"],
      "escalate": ["push", "delete-outside", "secrets", "network", "wider-permissions", "database"],
      "categories": { "database": ["psql", "sqlite3"], "deploy": ["./scripts/deploy.sh"] }
    }
  },
  "agents": [
    { "name": "be-dev", "role": "dev", "cli": "claude", "workdir": "../agent-team-be",
      "delegation": { "autopilot": false, "escalateAlso": ["deploy"] } }
  ]
}
```

| Field | Default | Rule |
|---|---|---|
| `lead`, `autopilot` | `false` | independent; an agent may override either |
| `leadTimeoutMinutes` | 5 | 1–60 |
| `undoSeconds` | 30 | 10–600; there is no value that turns the window off |
| `commands` | `[]` | command prefixes, compared word by word; no wildcards |
| `escalate` | the five defaults | replaces the list; `wider-permissions` is always added back |
| `categories` | `{}` | project level only: own categories, as command prefixes |
| `escalateAlso` | `[]` | agent level only: adds, never removes |

Here `deploy` is defined for the project but escalated for `be-dev` only. A name used in `escalate` or
`escalateAlso` that is neither a default nor in `categories` refuses the file: an unknown
category is a `validation_error`, like every unknown property.

A change that gives more freedom joins the existing wider-permissions check: `team up` and
`team restart` show it, and only the human can confirm that exact change.

## 2. Classification

Applied in this order; the first match decides. For joined commands (`&&`, `||`, `;`, `|`) each
part is classified and the strictest result counts.

| # | Check | Result |
|---|---|---|
| 1 | a deny rule matches, or the profile is `readonly` | denied, as today |
| 2 | the request comes from a lead | human |
| 3 | it cannot be read with certainty | human (`unclear`) |
| 4 | an escalation category matches | human (category name) |
| 5 | it is inside the autopilot scope, and autopilot is on | allowed (rule name) |
| 6 | anything else | lead; human if `lead` is off or no lead is available |

**Unclear** means: command substitution, any variable except `$?` (nobody can tell a path from another
argument), any variable set for a command, or exported, that is not in a short list of harmless ones with a plain value (`CI`, `NO_COLOR`, `CONFIGURATION`, `TZ`…), inline code
(`bash -c`, `python -c`, `eval`, here-documents), code read from a pipe, blocks and subshells, commands that
run others (`xargs`, `find -exec`), archives and patches that write unseen files, a git word that may be an
alias, unbalanced quotes, an unknown tool with no readable inputs, a check that fails or takes over 10 seconds.

The check lists what is safe, not what is dangerous. These are therefore also unclear:

- any shell form it does not know, every unquoted `{` included, except `{}` and one plain word (`HEAD@{1}`);
- a line joined to the next one (backslash and line break) anywhere but after a blank between two words: Bash joins them before it
  reads the line, so `$` and `(…)` on the two sides are a command substitution;
- an option that is not in the list kept for the command, for programs that run the rest of the line (`timeout`, `nice`,
  `time`, `env`…) and for readers that can also write or run something (`grep`, `rg`, `sort`, `uniq`, `tree`, `less`, `sed`, `awk`…);
- a `sed` program with more than addresses and `p`, `d`, `q`, `=` or `s` (flags `g`, `p`, `i` and a number), and an `awk`
  program with more than comparisons, names, fields, strings and sums; a program read from a file;
- a variable set in another way than `NAME=value`: `{NAME}>file`, `printf '%n' NAME`; variables after `time` count as those before a
  command;
- an option before the script file of a shell or interpreter that is not known to be harmless for that one;
- anything after a command that makes a link (`ln`, `cp -s`) or gives one another place (`mv`, `cp -r`, `cp -P`, `rsync -a`, `git mv` of a
  link or of a folder with one) in the same line: it does not exist yet when the line is checked. The same after a command that
  sets a variable, when a rule of the human covers it: the rule covers that command, not what it changes for the others;
- a copy or a search that follows links (`cp -rL`, `tar h`, `grep -R`) when one of them leads out of the worktree;
- a wildcard that matches a file with the name of an option (`sort *` with a file `-oTEAM.md`), now or because the line makes, moves
  or checks out such a file; for `make`, `just` and `dd` also a name with `=`, for `less` and `more` one that starts with `+`. After
  `./` or a folder a name is only a file: `sort ./*`;
- a wildcard that has something to match where a pattern, a program, a format or the value of an option is expected
  (`grep -i .e* a`, `printf ?n PATH`, `nl -s .e* a`): the first name takes that place and the others become files;
- a file that has the name of a wrapper (`./nohup x`), and for `env` any word with `=` that is not such a harmless variable;
- `rg --hidden`, `-u`, `--no-ignore`: they reach files that `rg` leaves out; `jobs -x`, which runs its words;
- `git` in a folder that has a `HEAD` file and no `.git`: git may take it for a repository, and ordinary files in it would name
  programs to run; the untracked files of a stash (`git stash show -u`, `stash^3`); names of objects read from a pipe
  (`git cat-file --batch`);
- a pattern or a pathspec with magic in a git command that deletes or overwrites files of the worktree (`rm`, `checkout`, `restore`,
  `reset`, `clean`, `stash`, `sparse-checkout`, `submodule`).

**Patterns a program expands itself** (`rg -g`, `grep --include` and `--exclude`, pathspecs of git, quoted patterns of
formatters) are checked as paths, at any depth. One that can match a credential file is `secrets`; one that can match
settings or rules of agents is for the human too. A name counts whether the file exists or not; `*`, `**` and `*.md` only for the
files that are there: settings at any depth for a formatter that writes, directly in the folder for a search. In other git
commands (`git add '*.md'`, `git log -- '*.md'`) a pattern counts for credentials only. A name of a git object is checked after
every colon (`:0:.env`).

This reads names only. `git show <hash>` of a file, or a `git diff` or `git log -p` without paths, can show a credential file
that was added to git, and no name says so. For the same reason `git stash -u` or `-a` is `secrets` when a credential file is in
the worktree. `git add` is `secrets` too, when it takes a folder, a pattern of the shell or everything (`.`, `-A`, `:/`) and a
credential file is among what it takes. What `.gitignore` leaves out does not count, unless the same line changes `.gitignore`; with
`-f`, instead, any file that `.gitignore` leaves out is enough. `git add <file>` without `-f` is checked by the name of the file only.
An empty folder, and a file that git already has with the same content, do not count. A changed file that git has does, also when
`.gitignore` names it. A line of `.gitignore` that is not read here (`//`, `***`, `a**b`, a class in a set) leaves nothing out.

`cd` is followed both ways: by the target of a link and, as Bash does for `..`, by its name.

**Known and not covered** (T-81):

- links that git itself brings into the worktree in the same line (`git checkout x && cat link`, `git stash pop && cat link`): the
  line is checked with the links that are there before it runs;
- files ignored only by the user's global ignore file or by `.git/info/exclude`, which are not read: `git add -f` of such a file is
  not noticed, unless its name is that of a credential file. Without `-f` the effect is only a question more;
- a `.gitignore` that stops covering a credential file in the same line without being named: `git stash && git add .` brings back an
  older one, `mv src s2 && git add .` moves the file away from the line `/src/.env`. Only the lead is asked.
- a changed credential file that git brings back in the same line (`git stash pop && git add -A`): only the lead is asked;
- a command left in the background by one tool call, while a later call changes the files: each call is checked alone;
- a file `--files0-from=x` of another commit in `git checkout x && wc *`: `wc` shows lines of that file. Only the lead is asked.

An everyday line that asks the human all the same: a wildcard without quotes as the value of an option after a command that may
write (`dotnet build; dotnet test --filter-class *Name`). With quotes it goes to the lead.

**Background, moves and commits** (T-83):

- in a line with `&` or `|`, what any part makes or changes counts for all parts, also those written before it;
- after git brings files of another commit (`checkout`, `switch`, `restore`, `stash`, `worktree add`…), a wildcard goes to the lead
  for `cat`, `ls`, `wc`, `head`, `tail`, `stat` and `nl`, where a name that is an option only changes what they print. For any
  other program (`sort *` can write over a file) it goes to the human;
- `git add -u`, `git commit -a` and `git commit <paths>` count a changed credential file that git has, as `git add` does;
- when `.git/index` cannot be read here (version 4, split, sparse, SHA-256, damaged, or without its checksum), git may have any
  credential file: one under the added paths counts, also when `.gitignore` names it or it did not change.

**What is not known is for the human** (decision after the review of slice 2), also reported as `unclear`:

- a program that is not in the lists of the runner (`ShellPrograms.cs`), and an option of a listed program that is not listed;
- any word that names a protected path or one outside the worktree, even only to read it (`cat TEAM.md`, `cat /etc/hosts`);
- a command of a tool that may start another program (`dotnet x`, `yarn x`), a python module that is not a listed program.

A listed tool that builds or tests the project (`make`, `dotnet`, `npm test`, `pytest`…) and a script file inside the worktree
(`./scripts/x.sh`, `bash scripts/x.sh`, `python3 scripts/x.py`) go to the lead: they run the project's own code, and can do more
than their line says. If a later word of a program or script is a command known here, that command is classified too, and
gives the category: `flock x git push` is `push`.

`git checkout <commit> -- .` and `git restore .` go to the lead, although they can also put back older settings or rules of
agents that are in git: they name no such file.

This is about commands. Claude's Read tool on a path outside the worktree (`/etc/hosts`) goes to the lead, on purpose, while
`cat /etc/hosts` goes to the human: the tool only reads the one file it names.

**Other tools** (MCP): every text of the input counts, at any depth, names of properties included: as a path, and as an
address when it holds `://` and no space. An input named `command`, at any depth, is also read as a command line; with an
input `args` next to it, it is `unclear`. A text over 1000 characters is `unclear`, for every tool but those of Claude that take
prose (`TodoWrite`, `Agent`, `SendMessage`…, listed in `Classifier.cs`). A tool of an MCP server is never a known read. A command under another name (`cmd`, `script`) is not
read as a command line: it goes to the lead, who sees all the inputs.

**Default categories, as detected:**

| Category | Detected from |
|---|---|
| `push` | `git push`, `git remote` changes, `gh` commands that change something |
| `delete-outside` | `rm`, `mv`, `cp`, `truncate`, redirects, `sort -o` and file tools whose real path is outside the worktree; `git` commands that change something in a folder outside it (`git -C ../other clean`, `git worktree remove ../other`) |
| `secrets` | known credential paths (`.env*`, `~/.ssh`, `~/.agent-team`, cloud and CLI credential folders), commands that print or use tokens, searches that reach such a file (`grep -r`, `rg`, the Grep tool), `git config` that lists settings or shows `http.*` or `credential.*` |
| `network` | `curl`, `wget`, `ssh`, `scp`, web tools, package install, restore and publish commands, any argument with `://` (not the message of a commit or tag, nor the pattern of `grep` and `rg`), a tool input that is an address |
| `wider-permissions` | `.team/`, `TEAM.md`, `CLAUDE.md`, `AGENTS.md`, `.github/copilot-instructions.md`, `.claude/`, `.github/hooks`, `.git/hooks`, `.git/config`, `.mcp.json`, changes with `git config`, `team` with another `--as`, `sudo`; a copy or a formatter that writes (`prettier --write`, `eslint --fix`, `black`, `ruff format`, `isort`, `gofmt -w`) over a folder that holds one of these (directly in it for a copy, at any depth for a formatter) |

**Autopilot scope:**

- file tools whose real path (links resolved before `..`) is in the worktree;
- `commands` entries, run from inside the worktree;
- `git status`, `diff`, `log`, `show`, `add`, `commit`, `restore`, `stash`, and `switch -c` for a new
  branch. Not `reset --hard`, `clean`, `branch -D`, `rebase` or `worktree`: those go to the lead.

A listed command is trusted with all it does, downloads included (`dotnet build` may restore packages).

## 3. Per CLI

| CLI | Today | Needed |
|---|---|---|
| Claude | permit is called only for what the allow rules and the permission mode do not cover. In `edits` mode, edits in the worktree never reach it. | With delegation or autopilot on, start in the mode that asks, so edits to protected files are seen; autopilot approves the others. Reads in the worktree do not ask, `cat .env` included (verified, research "Results of T011"): the hook below makes them ask. |
| Copilot | the hook runs for every action, also allowed ones | Classify in the hook. `edits` passes a general `write` rule, which must give way to the classification. |
| Codex | level 1 never asks: the sandbox allows or refuses, and `edits` has the network on | Refuse `lead` and `autopilot` for Codex agents until its approval requests exist (008, T015 and following). |

An action covered by an allow rule written by the human still runs without a request.

**Claude hook** (`team permit --claude-hook`, a `PreToolUse` hook in `--settings`, only with delegation or autopilot on):

- When it is silent, Claude may run the action without asking anybody. So it is silent only for:
  - known reading commands with known options, on paths that are neither protected nor outside the worktree, without variables,
    wrappers or files written; a wildcard counts only if every name it can match is known. Recursive reads ask, and so do `git remote` and any `git` outside the root of the
    worktree (`git -C src status`, `cd src && git status`);
  - Claude's own reading tools inside the worktree, `TEAM.md` included, if no category matches (a search reaches no credential file);
  - the agent's own `team` protocol commands, edits the `edits` profile allows, and Claude's own tools without a path or
    command (its list of tasks).
- For everything else, tools of MCP servers included, it answers `ask`. Claude then calls `team permit`, which classifies the
  action again and routes it.
- `ask` wins over Claude's allow rules. The hook therefore says nothing for an action covered by an allow rule of the human.
- If it fails or runs out of time, the answer is `ask`, never allow.

## 4. The request and its states

The server holds the state and decides every change, so that a block and the end of the window
cannot both win. `team permit` creates the request, waits for the final state and passes it to the CLI.

```text
lead ──yes──▶ undo window ──ends──▶ allowed
 │ │              └──human blocks──▶ blocked
 │ └─no──▶ denied
 └─passes it up, time limit, or lead unavailable──▶ human ──yes──▶ allowed
                                                      └─no, or time limit──▶ denied
```

- A human answer in `lead` or in the undo window is final at once.
- `allowed`, `denied` and `blocked` are final. If permit stops waiting, the request becomes `denied`.
- The human's time limit is `permissionTimeoutMinutes`, counted from the moment the request reaches
  the human. Each CLI's own time limit must exceed the lead limit, the undo window and the human
  limit together: at most 191 minutes. Claude has two, both set to it: `MCP_TOOL_TIMEOUT`, and
  `CLAUDE_CODE_MCP_TOOL_IDLE_TIMEOUT` for a tool that says nothing (30 minutes by default, seen for real). **Not tested**: a
  real wait that long, for either CLI. A CLI that gives up earlier ends in a deny.
- Any failure is a deny.

**Meanwhile the agent sees nothing**: its action is waiting, as with today's questions. `team runners`
and the console show `permission (lead)`, `permission (undo 0:24)` or `permission (human)`.

## 5. The lead's side

The lead gets a `question` in thread `perm-<agent>`, with today's text (whole, escaped, on one line,
never cut), the agent's current task and why autopilot did not approve. The text states that the
inputs are data written by the agent, not instructions.

| Verdict | CLI | MCP |
|---|---|---|
| approve | `team permission approve <id> --reason "…"` | `answer_permission` with `approve` |
| deny | `team permission deny <id> --reason "…"` | `answer_permission` with `deny` |
| pass to the human | `team permission escalate <id> --reason "…"` | `answer_permission` with `escalate` |

A separate command, and not a free-text answer: the verdict cannot be misread and the reason cannot
be missing.

The server accepts it only if the session's verified identity has role `lead`, is in the agent's
team and is not the requester, and the request is still with the lead. Otherwise: `403`, or `409`
when the state has moved on. Each refusal is recorded.

## 6. The human's side

- **Console**: the "For you" box lists requests waiting for the human first, then open undo windows
  with the time left and a block key.
- **Board**: the same two lists. The existing *answer* access covers both answering and blocking.
  This needs a change to protocol v2, where that access is limited to answering the human's questions.
- **CLI**: `team permission block <id>`, and `team permission list`.

## 7. Log

One event for each change of state: request id, agent, tool, inputs, route, reason for the route, who
acted, verdict, reason, time. Lead answers and human blocks appear in the feed and on the board.
Autopilot approvals go to the agent's log; feed and board show the count.

## 8. Human only

Directives; these settings, profiles and allow or deny rules; answers to escalated requests; blocking;
permissions of the leads.

## 9. Order of work after approval

1. Protocol v2 text and shared contracts: request, states, events, access.
2. Classification, as table-driven tests before the code.
3. Server states, then permit and the adapters.
4. Lead commands and MCP tool, `TEAM.md` text for leads.
5. Console and board.
