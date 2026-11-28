# CLI `team` v1

Installazione: `dotnet tool install -g AgentTeam.Cli` (comando `team`). Opzioni globali:
`--as <agente>` (oppure env `TEAM_AGENT`; default `human`), `--project <id|nome>` (default:
rilevato risalendo fino a `.team/config.json`), `--json` (output strutturato), `--server <url>`
(default da config). Errori ed exit code: `errors.md`.
Se manca il token di `--as <agente>` ma l'agente è già nel progetto (es. entrato con il tool MCP
`join`), la CLI legge ruolo e team con il token di `human` e fa la ripresa della sessione
(re-join con gli stessi dati), salvando il nuovo token. Ogni comando chiama l'endpoint REST
indicato.

## Server e progetto

| Comando | REST | Effetto |
|---|---|---|
| `team serve [--port 5199] [--data-dir ~/.agent-team]` | — | avvia il server (REST + MCP) in primo piano |
| `team init [--name <n>] [--board local]` | `POST projects` | crea `.team/config.json`, `.mcp.json` (merge), `TEAM.md`; salva il token `human` |
| `team projects` | `GET projects` | elenco progetti dell'istanza |
| `team status` | `GET health` + `GET teams` | server, progetto, team, membri e stato |

## Agenti

| Comando | REST |
|---|---|
| `team join <nome> --role <ruolo> [--team <t>] [--cli copilot\|claude\|codex\|other]` | `agents/join` (salva token in `~/.agent-team/credentials.json`) |
| `team team create <nome> [--lead <agente>]` | `POST teams` |
| `team members [--team <t>]` | `GET agents` |
| `team busy` / `team idle` | `PUT agents/me/status` |
| `team leave` | `agents/me/leave` |

## Messaggi

| Comando | REST |
|---|---|
| `team send <to>[,<to>...] "<testo>" [--type info] [--thread t] [--reply-to id] [--priority normal] [--ref kind:value[:pushed]]... [--key idem]` | `POST messages` |
| `team send @all "<testo>" --type directive` | `POST messages` (solo `human` e `lead`) |
| `team inbox [--all] [--limit 50] [--ack]` | `GET inbox` (`--ack` legge e conferma) |
| `team ack <id>... \| --all` | `POST messages/ack` |
| `team wait [--timeout 600]` | `GET inbox/wait` ripetuto; stampa solo i messaggi nuovi ed esce 0, o esce 10 al timeout |
| `team ask <to> "<domanda>" [--wait 300]` | `POST questions` ripetuto |
| `team answer <questionId> "<testo>"` | `POST messages` |
| `team thread <thread>` | `GET threads/{thread}` |
| `team watch [--team t] [--agent a] [--thread t] [--type x]` | `GET events/stream` (SSE) |

Output umano di `wait`/`inbox` (una riga di intestazione + corpo, pensato per essere letto da un
agente):
```
[01JD…] handoff  dev-1@default → tester  thread=login  priority=normal
Login pronto su feat/login
  refs: branch:feat/login (pushed) · commit:abc123
```

## Task, contratti, prenotazioni

| Comando | REST |
|---|---|
| `team board [--status s] [--mine]` | `GET tasks` |
| `team task add "<titolo>" [--desc d] [--assign a] [--team t] [--depends T-3]` | `POST tasks` |
| `team task show <T-n>` | `GET tasks/{id}` |
| `team task claim <T-n>` | `POST tasks/{id}/claim` |
| `team task assign <T-n> <agente>` | `POST tasks/{id}/assign` |
| `team task move <T-n> <status> [--reason r]` | `POST tasks/{id}/status` |
| `team contract publish <nome> <file> [--summary s]` | `POST contracts/{name}/versions` |
| `team contract show <nome> [--version n]` | `GET contracts/{name}` |
| `team contract list` · `team contract subscribe <nome>` | |
| `team reserve <pattern>... [--reason r] [--ttl 120]` · `team release <id>` · `team reservations` | `reservations` |

## File generati da `team init`

`.team/config.json` (committabile):
```json
{ "projectId": "01JD…", "name": "shop-backend", "server": "http://127.0.0.1:5199",
  "board": { "provider": "local" }, "protocolVersion": "1.0" }
```
`.mcp.json` (merge della voce `agent-team`):
```json
{ "mcpServers": { "agent-team": { "type": "http", "url": "http://127.0.0.1:5199/mcp/01JD…" } } }
```
`TEAM.md`: istruzioni per gli agenti (template in `src/AgentTeam.Cli/Templates/TEAM.md`).
`~/.agent-team/credentials.json` (fuori dal repo, permessi 600):
`{ "<projectId>": { "human": "<token>", "dev-1": "<token>" } }`.
