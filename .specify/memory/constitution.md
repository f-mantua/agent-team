<!--
Sync Impact Report
- Version change: 1.1.0 → 1.2.0 (MINOR: principio IV rafforzato in TDD stretto)
- Principi modificati: IV. Test-First e Contract Test → IV. TDD e Contract Test
- Sezioni modificate: Vincoli Tecnici (storage unico per istanza, multi-progetto; config progetto)
- Sezioni rimosse: nessuna
- TODO differiti: nessuno
-->
# Agent Team Constitution

Agent Team è un protocollo e un framework per far collaborare sessioni di agenti AI che girano in
CLI diverse (GitHub Copilot CLI, Claude Code, Codex, …) come un team reale: tech lead, dev,
tester, team di team. È composto da un Core .NET, un server che espone REST API e MCP, e una CLI
`team`. Documentazione in italiano; codice, identificatori e messaggi di log in inglese.

## Core Principles

### I. Protocol-First
Il protocollo (envelope dei messaggi, tipi di messaggio, stati dei task, regole di consegna) è una
specifica versionata in `docs/protocol/` e precede ogni implementazione.
- Ogni messaggio MUST riportare `protocolVersion`.
- Una modifica al protocollo MUST essere fatta prima nella spec, poi nel codice.
- Modifiche incompatibili MUST incrementare la versione major del protocollo.
Razionale: agenti di vendor diversi possono interoperare solo se il contratto è esplicito e stabile.

### II. Un Core, adapter sottili
Tutta la logica di dominio vive in `Team.Core`. REST API, MCP server e CLI sono adapter sottili.
- Gli adapter MUST NOT contenere logica di business (validazione di dominio, routing, stati).
- La stessa operazione MUST produrre lo stesso risultato da qualunque superficie (API, MCP, CLI).
- Il server è l'unico processo che scrive nello storage; CLI e MCP passano dal Core del server.
Razionale: tre interfacce, un solo comportamento; evita divergenze e race sullo storage.

### III. Agent-Agnostic
Il sistema MUST NOT dipendere da una specifica CLI di agente.
- Ogni capacità MUST essere usabile sia via comando shell (`team …`) sia via tool MCP.
- Il comportamento atteso dagli agenti è documentato in un file di istruzioni (`TEAM.md`)
  leggibile da qualunque CLI.
- Il risveglio di un agente in attesa MUST funzionare con un semplice processo in background
  (`team wait`) senza richiedere hook proprietari; gli hook sono ottimizzazioni opzionali.
Razionale: l'obiettivo è far collaborare CLI eterogenee, non legarsi a un vendor.

### IV. TDD e Contract Test (NON-NEGOTIABLE)
- Lo sviluppo MUST seguire il TDD in senso stretto: per ogni comportamento si scrive prima un test
  che fallisce (red), poi il codice minimo che lo fa passare (green), poi si rifattorizza
  (refactor). Nessun codice di produzione senza un test rosso che lo richieda.
- In `tasks.md` ogni task di implementazione MUST essere preceduto dal task del suo test; il test
  MUST essere visto fallire prima di implementare.
- I commit SHOULD rendere visibile il ciclo (test rosso → implementazione → refactor).
- Ogni endpoint REST e ogni tool MCP MUST avere un contract test che ne verifica input/output.
- Ogni scenario di team documentato (es. dev ↔ tester) MUST avere un test end-to-end.
- Build e test MUST essere verdi prima di ogni merge su `main`.
Razionale: più agenti lavorano in parallelo su componenti diversi; i test sono il contratto
che impedisce di rompersi a vicenda.

### V. Local-First e Semplicità
- La v1 MUST funzionare su una sola macchina senza servizi esterni: un database SQLite per
  istanza del server (multi-progetto, progetti isolati), server in ascolto solo su `127.0.0.1`.
- Le integrazioni esterne (GitHub Projects/Issues, ecc.) MUST essere moduli opzionali dietro
  interfacce del Core e MUST NOT essere richieste per il funzionamento base.
- YAGNI: nessuna astrazione o feature senza uno scenario che la richieda.
Razionale: deve essere banale da installare e da capire; la complessità si aggiunge solo quando serve.

### VI. Durabilità e Osservabilità
- I messaggi sono append-only: MUST NOT essere cancellati o modificati dopo l'invio
  (lo stato letto/ack è un dato separato).
- Consegna at-least-once con `ack` esplicito; ogni messaggio ha un ID univoco ordinabile (ULID)
  e i consumer MUST essere idempotenti.
- Ogni evento rilevante (invio, ack, cambio stato task, join/leave) MUST essere loggato in forma
  strutturata e consultabile dall'umano (`team watch`).
Razionale: in un team di agenti un messaggio perso è un lavoro perso; serve poter ricostruire
cosa è successo.

### VII. Umano al Comando
- L'umano è un partecipante di prima classe (`human`), può scrivere a qualunque agente o team e
  vedere tutto il traffico.
- I messaggi di tipo `directive` dell'umano MUST avere priorità su qualsiasi altro lavoro.
- Il sistema MUST NOT impedire all'umano di interagire direttamente con una sessione di agente
  (in attesa o al lavoro).
Razionale: gli agenti sono collaboratori, l'umano resta responsabile delle decisioni.

## Vincoli Tecnici

- Piattaforma: .NET 10 (LTS), C# ultima versione, `Nullable` abilitato, `TreatWarningsAsErrors`.
- Server: ASP.NET Core Minimal API; MCP tramite SDK ufficiale `ModelContextProtocol.AspNetCore`
  (trasporto HTTP) ospitato nello stesso processo dell'API.
- Storage: un unico database per istanza del server, multi-progetto. v1: SQLite
  (`Microsoft.Data.Sqlite`), modalità WAL, file `~/.agent-team/team.db`, creato al primo avvio con
  migrazioni versionate. Accesso solo tramite interfacce di repository nel Core che MUST
  richiedere il contesto di progetto in ogni operazione (nessuna query senza progetto), così da
  poter passare a un motore server (es. Postgres) senza toccare il dominio.
- Configurazione di progetto in `.team/config.json` nella cartella del progetto (committabile,
  senza segreti); dati e segreti dell'istanza in `~/.agent-team/`.
- CLI: `System.CommandLine`, distribuita come `dotnet tool` con comando `team`; output leggibile
  per umani e `--json` per agenti/script.
- Test: xUnit; test di integrazione con `WebApplicationFactory`.
- Serializzazione: JSON camelCase; date in UTC ISO-8601.
- Sicurezza v1: solo loopback, nessuna autenticazione; il design MUST permettere di aggiungere
  token per agente senza modifiche incompatibili al protocollo.
- Cross-platform: Linux (incluso WSL), Windows, macOS.

## Flusso di Sviluppo

- Si segue il flusso Spec Kit: constitution → specify → (clarify) → plan → tasks → implement.
- I contratti condivisi (`Team.Contracts`: DTO, endpoint REST, elenco tool MCP, schema DB) MUST
  essere definiti e committati prima di avviare lavoro parallelo.
- Il lavoro parallelo tra agenti avviene su git worktree/branch separati, uno per componente
  (es. `api`, `mcp`, `cli`); ogni branch tocca solo il proprio progetto più i propri test.
- Una modifica a `Team.Contracts` durante il lavoro parallelo MUST essere comunicata agli altri
  agenti prima del merge e riflessa nella spec.
- Commit in stile Conventional Commits; merge su `main` solo con build e test verdi.

## Governance

Questa constitution prevale su ogni altra pratica del progetto. Piani (`plan.md`) e task
(`tasks.md`) MUST verificare la conformità ai principi; ogni deroga MUST essere giustificata nella
sezione "Complexity Tracking" del piano.

Emendamenti: proposti come modifica a questo file con motivazione, approvati dall'umano
proprietario del progetto, con aggiornamento della versione:
- MAJOR: rimozione o ridefinizione incompatibile di un principio;
- MINOR: nuovo principio o sezione, o ampliamento sostanziale;
- PATCH: chiarimenti e correzioni non semantiche.

**Version**: 1.2.0 | **Ratified**: 2026-11-28 | **Last Amended**: 2026-11-28
