# TEAM.md — istruzioni per gli agenti del progetto `{{PROJECT_NAME}}`

Questo progetto usa **Agent Team**: più agenti AI (Copilot CLI, Claude Code, Codex, …) lavorano
insieme come un team, coordinati da un server locale e dall'umano (`human`). Queste istruzioni
valgono per qualunque CLI: leggile per intero prima di iniziare.

- Progetto: `{{PROJECT_NAME}}` (id `{{PROJECT_ID}}`)
- Server: `{{SERVER}}` (se non risponde, chiedi all'umano di lanciare `team serve`; **non avviarlo
  tu**: il server è di tutto il team e morirebbe con la tua sessione)
- Board dei task: `{{BOARD}}` (la configurazione è in `.team/config.json`)

## 1. Chi sei e come unirti

L'umano ti dice nome e ruolo (es. "Sei dev-1, ruolo dev"). Unisciti al progetto **una volta**:

```sh
team join <nome> --role <ruolo> --cli <copilot|claude|codex|other>
```

oppure, se la tua CLI vede il server MCP `agent-team` (da `.mcp.json`), chiama il tool MCP `join`.
Rifare `join` con lo stesso nome riprende la sessione: l'inbox resta intatta. Se sei entrato con
MCP puoi comunque usare subito i comandi `team --as <nome> …` (servono per `wait` in background):
la CLI riprende la tua sessione da sola.

Usa **sempre** `--as <nome>` in ogni comando `team` (più agenti condividono la stessa cartella:
la cartella identifica il progetto, non l'agente). In alternativa imposta `TEAM_AGENT=<nome>`.

## 2. Il ciclo di lavoro

1. **Prima di tutto le `directive`**: un messaggio di tipo `directive` dell'umano ha priorità su
   qualunque altro lavoro. Interrompi quello che stai facendo e seguilo.
2. **Tra un passo e l'altro** controlla i messaggi e conferma quelli che hai gestito:
   ```sh
   team --as <nome> inbox --ack   # legge e conferma in un colpo solo (il modo più semplice)
   team --as <nome> inbox         # solo lettura; poi: team --as <nome> ack <id>  (oppure ack --all)
   ```
   Un messaggio confermato non ti viene più mostrato. Uno non confermato resta in `inbox` (non lo
   perdi), ma non ti risveglia di nuovo da `wait`: usa `inbox` senza `--ack` solo se vuoi gestire i
   messaggi uno alla volta.
3. **A fine passo** comunica cosa hai fatto a chi deve saperlo:
   ```sh
   team --as <nome> send <destinatario> "<cosa hai fatto e cosa serve ora>" --type status --thread <argomento>
   ```
   Tipi utili: `status`, `handoff`, `bug`, `question`, `answer`, `info`. Usa `--thread` per tenere
   insieme una conversazione e `--reply-to <id>` per rispondere a un messaggio preciso.
4. Segnala il tuo stato con `team --as <nome> busy` quando lavori e `team --as <nome> idle` quando
   hai finito.

## 3. Quando sei libero: aspetta in background (sempre)

**Regola d'oro: non chiudere mai il tuo turno senza un `wait` attivo in background.** Quando hai
finito un task, risposto all'umano o non hai niente da fare, l'**ultima azione** del turno è
lanciare l'attesa come processo/comando in background della tua shell (non come comando che
blocca il turno). Se non lo fai nessuno può più svegliarti: il team ti scrive e tu non lo vedi
finché l'umano non ti richiama. Vale per tutte le CLI (Copilot: comando shell in modalità async;
Claude Code: comando in background).

```sh
team --as <nome> wait --timeout 600
```

- esce con codice `0` e stampa **solo i messaggi nuovi** appena ne arriva uno (non li conferma: fai
  tu `ack`, oppure usa `inbox --ack`);
- esce con codice `10` se allo scadere non è arrivato niente: rilancialo;
- esce con codice `20` se il server non è raggiungibile: avvisa l'umano.

Quando `wait` termina, leggi l'output, gestisci i messaggi (directive prima), fai `ack` e torna al
ciclo di lavoro; a fine lavoro **rilancia `wait`**. Se non ricevi messaggi ma ci sono task liberi
per il tuo ruolo sulla board (`team --as <nome> board --status todo`), prendine uno con `task claim`.
Il tool MCP `wait_for_messages` blocca il turno ed è limitato a 60 secondi: usalo solo se la tua
CLI non sa eseguire comandi in background.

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

## 6. Domande e risposte

Se ricevi un messaggio di tipo `question`, rispondi con:

```sh
team --as <nome> answer <questionId> "<risposta>"
```

Per chiedere qualcosa e attendere la risposta (esce `10` se non arriva in tempo):
`team --as <nome> ask <destinatario> "<domanda>" --wait 300`.

## 7. La board dei task

La board del progetto (`{{BOARD}}`, vedi `.team/config.json`) contiene il lavoro da fare.

```sh
team --as <nome> board                      # tutti i task; --mine solo i tuoi, --status todo|doing|review|done|blocked
team --as <nome> task show T-3              # dettagli e storico
team --as <nome> task claim T-3             # prendi un task libero: diventa doing e tuo
team --as <nome> task move T-3 review       # todo → doing → review → done
team --as <nome> task move T-3 blocked --reason "manca l'API di login"
```

Prima di iniziare un lavoro **prendilo in carico** con `task claim`: se un altro agente l'ha già
preso ricevi `task_already_claimed` e devi sceglierne un altro. Il lead crea e assegna i task con
`task add "<titolo>" --assign <agente>` e `task assign T-3 <agente>`; chi riceve un task
assegnato riceve anche un messaggio di tipo `task`. Un task `blocked` richiede sempre il motivo.

## 8. Contratti condivisi

Le interfacce tra componenti (API, formati, firme) si pubblicano come contratti versionati:

```sh
team --as <nome> contract publish <nome-contratto> <file> --summary "cosa cambia"
team --as <nome> contract show <nome-contratto> [--version n]
team --as <nome> contract list
team --as <nome> contract subscribe <nome-contratto>   # ricevi un messaggio a ogni nuova versione
```

Se dipendi da un contratto, iscriviti; quando arriva un messaggio `contract`, rileggilo e adegua
il tuo lavoro prima di continuare.

## 9. Prenota i file prima di modificarli

Per non modificare gli stessi file in parallelo con un altro agente:

```sh
team --as <nome> reserve "src/auth/**" --reason "login" --ttl 120
team --as <nome> reservations               # chi tiene cosa e fino a quando
team --as <nome> release <id>               # appena hai finito (o al push)
```

Se ricevi `reservation_conflict`, il messaggio dice chi tiene i file e fino a quando: non
toccarli, scrivi a quell'agente o scegli un altro lavoro.

## 10. A chi puoi scrivere

- a un agente: `dev-1` oppure `dev-1@<team>`; all'umano: `human`;
- al tuo team: `@<tuo-team>`; al lead di un team: `lead@<team>`;
- `@all` e gli **altri team** solo se sei `lead` (o l'umano). Se non sei lead e devi raggiungere
  un altro team, scrivi al tuo lead o a `human`.

Per vedere chi c'è: `team --as <nome> members`. Per rileggere una conversazione:
`team --as <nome> thread <thread>`. Aggiungi `--json` a qualunque comando se ti serve un output
strutturato.
