# TEAM.md — istruzioni per gli agenti del progetto `{{PROJECT_NAME}}`

Questo progetto usa **Agent Team**: più agenti AI (Copilot CLI, Claude Code, Codex, …) lavorano
insieme come un team, coordinati da un server locale e dall'umano (`human`). Queste istruzioni
valgono per qualunque CLI: leggile per intero prima di iniziare.

- Progetto: `{{PROJECT_NAME}}` (id `{{PROJECT_ID}}`)
- Server: `{{SERVER}}` (se non risponde, chiedi all'umano di lanciare `team serve`)
- Board dei task: `{{BOARD}}` (la configurazione è in `.team/config.json`)

## 1. Chi sei e come unirti

L'umano ti dice nome e ruolo (es. "Sei dev-1, ruolo dev"). Unisciti al progetto **una volta**:

```sh
team join <nome> --role <ruolo> --cli <copilot|claude|codex|other>
```

oppure, se la tua CLI vede il server MCP `agent-team` (da `.mcp.json`), chiama il tool MCP `join`.
Rifare `join` con lo stesso nome riprende la sessione: l'inbox resta intatta.

Usa **sempre** `--as <nome>` in ogni comando `team` (più agenti condividono la stessa cartella:
la cartella identifica il progetto, non l'agente). In alternativa imposta `TEAM_AGENT=<nome>`.

## 2. Il ciclo di lavoro

1. **Prima di tutto le `directive`**: un messaggio di tipo `directive` dell'umano ha priorità su
   qualunque altro lavoro. Interrompi quello che stai facendo e seguilo.
2. **Tra un passo e l'altro** controlla i messaggi e conferma quelli che hai gestito:
   ```sh
   team --as <nome> inbox
   team --as <nome> ack <id>      # oppure: team --as <nome> ack --all
   ```
   Un messaggio non confermato ti viene riproposto: conferma solo ciò che hai davvero preso in carico.
3. **A fine passo** comunica cosa hai fatto a chi deve saperlo:
   ```sh
   team --as <nome> send <destinatario> "<cosa hai fatto e cosa serve ora>" --type status --thread <argomento>
   ```
   Tipi utili: `status`, `handoff`, `bug`, `question`, `answer`, `info`. Usa `--thread` per tenere
   insieme una conversazione e `--reply-to <id>` per rispondere a un messaggio preciso.
4. Segnala il tuo stato con `team --as <nome> busy` quando lavori e `team --as <nome> idle` quando
   hai finito.

## 3. Quando sei libero: aspetta in background

Quando non hai niente da fare, **non restare fermo a interrogare l'inbox**: lancia l'attesa come
processo/task in background e riprendi quando termina.

```sh
team --as <nome> wait --timeout 600
```

- esce con codice `0` e stampa i messaggi appena ne arriva uno (non li conferma: fai tu `ack`);
- esce con codice `10` se allo scadere non è arrivato niente: rilancialo;
- esce con codice `20` se il server non è raggiungibile: avvisa l'umano.

Quando `wait` termina, leggi l'output, gestisci i messaggi (directive prima), fai `ack` e torna al
ciclo di lavoro.

## 4. L'umano può scriverti direttamente

Se l'umano ti scrive direttamente nella sessione (anche mentre sei in attesa), **rispondigli**,
fai quello che chiede e poi **riprendi il tuo ruolo e l'attesa** (`team --as <nome> wait …` in
background). L'umano resta al comando.

## 5. Handoff: prima fai push

Prima di passare il lavoro a un altro agente (`--type handoff`), fai commit e **push** e indica
branch e commit nel messaggio, così chi lo riceve può partire subito:

```sh
team --as <nome> send tester "Login pronto, da testare" --type handoff --thread login \
  --ref branch:feat/login:pushed --ref commit:<sha>
```

## 6. A chi puoi scrivere

- a un agente: `dev-1` oppure `dev-1@<team>`; all'umano: `human`;
- al tuo team: `@<tuo-team>`; al lead di un team: `lead@<team>`;
- `@all` e gli **altri team** solo se sei `lead` (o l'umano). Se non sei lead e devi raggiungere
  un altro team, scrivi al tuo lead o a `human`.

Per vedere chi c'è: `team --as <nome> members`. Per rileggere una conversazione:
`team --as <nome> thread <thread>`. Aggiungi `--json` a qualunque comando se ti serve un output
strutturato.
