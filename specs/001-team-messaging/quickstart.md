# Quickstart / Validazione: Team Messaging v1

Guida per verificare end-to-end la feature. Dettagli di comandi ed endpoint: `contracts/`.

## Prerequisiti
- .NET SDK 10 (`dotnet --version` → 10.0.x), GitHub Copilot CLI, Claude Code (per SC-005).
- Repo `agent-team` clonato.

## 1. Build, test, installazione
```bash
dotnet build -warnaserror
dotnet test                                  # unit + contract + isolation + e2e
dotnet pack src/AgentTeam.Cli -o ./nupkg
dotnet tool install -g AgentTeam.Cli --add-source ./nupkg
team --version
```
Se .NET è installato in `~/.dotnet` (non di sistema), il tool globale richiede
`export DOTNET_ROOT=$HOME/.dotnet` e `~/.dotnet/tools` nel `PATH`.
Atteso: build senza warning, tutti i test verdi.

## 2. Avvio server e due progetti (US8, SC-009, SC-010)
```bash
team serve                                   # terminale dedicato
mkdir -p /tmp/p1 /tmp/p2
cd /tmp/p1 && team init --name shop          # < 1 minuto, crea .team/config.json, .mcp.json, TEAM.md
cd /tmp/p2 && team init --name shop          # atteso: errore project_name_conflict con suggerimento
cd /tmp/p2 && team init --name app
team projects                                # atteso: shop, app con ID diversi
```

## 3. Scenario dev ↔ tester solo CLI (US1, SC-002)
```bash
cd /tmp/p1
team join dev-1 --role dev --cli copilot
team join tester --role tester --cli claude
team --as tester wait --timeout 60 &         # tester in attesa in background
team --as dev-1 send tester "Login pronto" --type handoff --thread login --ref branch:feat/login:pushed
# atteso: il wait termina entro 2 s e stampa il messaggio (exit 0)
team --as tester send dev-1 "password vuota non validata" --type bug --thread login
team --as dev-1 inbox                        # atteso: il bug
team --as dev-1 ack --all
team thread login                            # atteso: 2 messaggi in ordine
```
Isolamento: in `/tmp/p2` `team join tester --role tester` e `team --as tester inbox` → vuota.

## 4. Umano (US2)
```bash
team watch                                   # terminale dedicato: vede tutto entro 2 s
team send dev-1 "prima il logout" --type directive
team --as dev-1 inbox                        # atteso: la directive è la prima
team ask tester "a che punto sei?" --wait 60 &
team --as tester inbox ; team --as tester answer <questionId> "test al 50%"
# atteso: il comando ask stampa la risposta
```

## 5. Task board, contratti, prenotazioni (US4, US5, US6)
```bash
team join tl --role lead && team team lead default tl                # imposta il lead del team default
team --as tl task add "Implementa login" --assign dev-1  # atteso: dev-1 riceve messaggio task
team --as tl task add "Logout"
team --as dev-1 task claim T-2 & team --as tester task claim T-2     # atteso: uno solo vince
team --as dev-1 task move T-1 blocked --reason "manca API"           # atteso: tl (lead) notificato
echo "login(user, pwd): Token" > /tmp/auth.md
team --as tester contract subscribe auth-lib
team --as dev-1 contract publish auth-lib /tmp/auth.md               # v1
team --as dev-1 contract publish auth-lib /tmp/auth.md --summary "v2" # tester notificato
team --as dev-1 reserve "src/auth/**"
team --as tester reserve src/auth/login.cs                           # atteso: reservation_conflict
```

## 6. Più team (US7)
```bash
team team create frontend
team join fe-1 --role dev --team frontend
team --as dev-1 send @frontend "firme pubblicate"   # atteso: solo membri frontend
```

## 7. Riavvio (SC-003)
Fermare `team serve` durante lo scenario 3 (un `wait` aperto → termina con errore recuperabile),
riavviare, `team --as tester inbox`: atteso nessun messaggio, task o contratto perso.

## 8. Agenti reali (US3, SC-004, SC-005)
1. In `/tmp/p1` aprire Copilot CLI: deve vedere il server MCP `agent-team` da `.mcp.json`.
   Prompt: "Leggi TEAM.md. Sei dev-1, ruolo dev." → l'agente chiama `join` e lancia `team wait`
   in background.
2. In un altro terminale aprire Claude Code nella stessa cartella: "Leggi TEAM.md. Sei tester."
3. Dal terminale umano: `team send dev-1 "crea hello.txt e passalo al tester" --type directive`.
4. Atteso: dev-1 crea il file, invia handoff; il tester si sveglia, verifica, risponde; l'umano
   vede tutto in `team watch`. Entrare in una delle sessioni e fare una domanda: l'agente risponde
   e poi riprende l'attesa.
