# Research: Team Messaging v1

Data: 2026-11-28. Ogni voce: **Decisione** · **Razionale** · **Alternative considerate**.

## R1. Runtime e versioni dei pacchetti

- **Decisione**: .NET 10 (SDK 10.0.404, LTS). Pacchetti:
  `ModelContextProtocol.AspNetCore` 2.4.0, `Microsoft.Data.Sqlite` 10.0.15, `System.CommandLine`
  3.0.0, `Ulid` 1.4.1, `Microsoft.AspNetCore.Mvc.Testing` 10.0.15, `xunit.v3` 4.0.x,
  `ModelContextProtocol` (client) 2.4.0 nei test MCP.
- **Razionale**: LTS fino a fine 2028, richiesto dalla constitution. .NET 11 è uscito ma è STS.
  Le versioni scelte sono pubblicate da almeno 2 settimane.
- **Alternative**: .NET 11 (STS, ciclo di supporto breve); Dapper sopra SQLite (scartato: poche
  query, ADO.NET diretto è sufficiente e senza dipendenze); EF Core (scartato: pesante, migrazioni
  meno controllabili, overhead inutile per ~14 tabelle).

## R2. Ospitare MCP nello stesso processo dell'API

- **Decisione**: `builder.Services.AddMcpServer().WithHttpTransport(o => o.SessionMode = Stateful)
  .WithTools<...>()` e `app.MapMcp("/mcp/{projectId}")`.
- **Razionale**: `MapMcp(pattern)` usa `MapGroup(pattern)`, quindi accetta parametri di route: il
  progetto è nell'URL e ogni sessione MCP è vincolata a un progetto (FR-034/035). La modalità
  **stateful** (il default dell'SDK è stateless) permette di legare la sessione MCP all'agente dopo
  il tool `join`, così gli agenti non devono ripassare la propria identità a ogni chiamata.
- **Fallback**: ogni tool accetta un parametro opzionale `agent` + `token`; se la sessione non è
  legata (es. riavvio server) il tool risponde `not_joined` e l'agente richiama `join` (che fa
  resume dello stesso nome e recupera l'inbox).
- **Alternative**: server MCP stdio separato che chiama la REST (scartato: un processo in più per
  sessione e una config diversa per CLI); progetto via header `X-Team-Project` (valido, tenuto come
  alternativa: entrambe le CLI supportano header in `.mcp.json`).

## R3. Configurazione MCP per le CLI

- **Decisione**: `team init` scrive `.mcp.json` nella root del progetto:
  `{"mcpServers":{"agent-team":{"type":"http","url":"http://127.0.0.1:5199/mcp/<projectId>"}}}`.
- **Razionale**: Copilot CLI 1.0.117 carica la config di workspace da `.mcp.json` o
  `.github/mcp.json` (verificato con `copilot mcp --help`); Claude Code legge `.mcp.json`. Un solo
  file per entrambe le CLI. Se il file esiste già, `init` unisce la voce `agent-team` senza toccare
  le altre.
- **Da verificare in implementazione**: che Copilot accetti esattamente lo stesso schema di Claude
  (`type: "http"`); in caso contrario `init` scrive anche `.github/mcp.json` nel formato Copilot.

## R4. Risveglio: `team wait` = long-poll HTTP

- **Decisione**: endpoint `GET .../inbox/wait?timeoutSeconds=N` (N ≤ 120) che risponde appena c'è
  almeno un messaggio non confermato, altrimenti `204` allo scadere. `team wait --timeout 600`
  ripete i long-poll fino al timeout totale. Nel Core un `IInboxNotifier` in-process (un
  `TaskCompletionSource` per agente, segnalato a ogni consegna) evita polling sul database.
- **Razionale**: funziona con qualunque CLI che lanci un comando in background (FR-014/015), latenza
  sub-secondo (SC-001), nessuna conferma implicita (FR-016): `wait` restituisce ma non fa ack.
  Lo stesso long-poll funziona verso un server remoto (porta aperta per v3).
- **Alternative**: polling del DB ogni N secondi (latenza e carico); SSE/WebSocket per `wait`
  (inutile: il comando deve terminare per svegliare l'agente); notifiche MCP (le CLI non le
  inoltrano al modello).
- Nel tool MCP `wait_for_messages` il timeout massimo è 60 s (le CLI applicano timeout alle
  chiamate tool); la documentazione per gli agenti raccomanda `team wait` in background.

## R5. Vista in tempo reale (`team watch`)

- **Decisione**: Server-Sent Events su `GET .../events/stream` con filtri (team, agent, thread,
  type) e `Last-Event-ID` per riprendere.
- **Razionale**: unidirezionale, nativo in ASP.NET Core 10 (`TypedResults.ServerSentEvents`),
  facile da consumare dalla CLI. SC-008 (< 2 s).

## R6. Storage: SQLite unico per istanza

- **Decisione**: `~/.agent-team/team.db` (override con `--data-dir` / `AGENT_TEAM_HOME`),
  `journal_mode=WAL`, `foreign_keys=ON`, `busy_timeout=5000`. Migrazioni SQL embedded e numerate
  (`0001_init.sql`, …) applicate all'avvio in una transazione, versione in tabella
  `schema_migrations`. Una sola connessione di scrittura serializzata (`SemaphoreSlim`) + letture
  concorrenti.
- **Razionale**: il server è l'unico processo che scrive (constitution II); 20 agenti (SC-007)
  generano un carico trascurabile per SQLite. Ogni tabella ha `project_id` e ogni metodo di
  repository riceve un `ProjectId`: l'isolamento (FR-034, SC-009) è strutturale e coperto da test.
- **Alternative**: un DB per progetto (scartato dall'utente: meno orientato al cloud); LiteDB
  (meno standard, migrazione a Postgres più difficile).

## R7. Identificativi e ordinamento

- **Decisione**: ULID per progetti, messaggi, task, eventi, prenotazioni (`Ulid` package),
  serializzati come stringa di 26 caratteri. Ordine cronologico = ordine lessicografico.
- **Razionale**: univoci senza coordinamento, ordinabili (FR-005), sicuri per multi-macchina (v3).

## R8. Identità dell'agente e token

- **Decisione**: `join` restituisce un token opaco (32 byte random, base64url), salvato dal server
  come hash SHA-256. La CLI salva i token in `~/.agent-team/credentials.json` indicizzati per
  `projectId` + agente; i comandi usano `--as <agente>` o la variabile `TEAM_AGENT`. L'umano è
  l'agente `human`, creato da `team init` con token salvato automaticamente. REST: header
  `Authorization: Bearer <token>`.
- **Razionale**: più agenti lavorano nella stessa cartella (dev e tester nello stesso repo), quindi
  la cartella identifica il progetto ma non l'agente. Il token è già nel protocollo per v3
  (FR-039). Re-`join` con lo stesso nome dalla stessa macchina = resume (nuovo token, inbox
  intatta); in v1 il resume è consentito sempre (nessuna autenticazione utente).

## R9. Rilevamento del progetto

- **Decisione**: la CLI risale dalla cartella corrente fino a trovare `.team/config.json`
  (come git con `.git`); override `--project <id|nome>`. Nell'MCP il progetto viene dall'URL.
  `.team/config.json` è committabile; `team init` aggiunge al `.gitignore` del progetto solo le
  eventuali voci locali (nessun segreto vive in `.team/`).

## R10. Prenotazione file: rilevamento sovrapposizioni

- **Decisione**: pattern stile glob relativi alla root del progetto. Due pattern si sovrappongono
  se il prefisso statico (fino al primo carattere jolly) di uno è prefisso dell'altro, oppure se
  uno dei due, senza jolly, corrisponde all'altro (`Microsoft.Extensions.FileSystemGlobbing`).
  Scadenza di default 2 h, rinnovabile.
- **Razionale**: conservativo (può segnalare falsi conflitti, mai mancarne di reali); advisory,
  quindi un falso positivo costa poco.

## R11. Errori uniformi tra superfici

- **Decisione**: il Core restituisce `Result<T>` con `TeamError(code, message, details)`; codici
  stabili elencati in `contracts/errors.md`. REST → `application/problem+json` con `code`; MCP →
  risultato tool `isError: true` con lo stesso JSON; CLI → messaggio su stderr e exit code mappato.
- **Razionale**: SC-006 (stesso comportamento) diventa verificabile confrontando i codici.

## R12. Avvio del server

- **Decisione**: `team serve` (in primo piano) avvia l'host ASP.NET Core in-process; porta default
  5199 su `127.0.0.1`, configurabile in `~/.agent-team/server.json` o `--port`. Gli altri comandi,
  se il server non risponde, falliscono in < 3 s con `server_unreachable` e il suggerimento
  `team serve`. Avvio automatico in background rimandato.
- **Razionale**: un solo strumento da installare (`dotnet tool install`), comportamento esplicito.

## R13. Test end-to-end con agenti simulati

- **Decisione**: test E2E che lanciano il server con `WebApplicationFactory` (porta reale su
  Kestrel per i test CLI) ed eseguono i comandi CLI in-process (`RootCommand.Parse(...).InvokeAsync`)
  simulando dev e tester; test MCP con il client dell'SDK `ModelContextProtocol`. Verifica manuale
  con Copilot CLI + Claude Code descritta in `quickstart.md` (SC-005).

## Note di implementazione (Fase A)

- **R11 rivisto**: il Core segnala gli errori con `TeamException(code, message, details)` invece di
  `Result<T>`; gli adapter la traducono (REST: middleware `ErrorMapping`; MCP: `isError`; CLI: exit
  code). Mappatura HTTP/exit in `AgentTeam.Contracts.ErrorCatalog`, unica fonte.
- **Orologio**: si usa `TimeProvider` di .NET (in test `FakeTimeProvider`) al posto di `IClock`.
- **Storage**: un'unica astrazione `ITeamStore` con `ReadAsync`/`WriteAsync`; ogni `WriteAsync` è
  una transazione serializzata (rende atomici claim e numerazione dei task).
- **Broadcast**: `@team` e `@all` non includono l'umano (che vede tutto con `team watch`).
- **Nomi**: nomi di agenti, team e indirizzi vengono normalizzati in minuscolo.
- Gli endpoint REST di US1 e dei team sono stati scritti in Fase A per sbloccare il track CLI.
- **Più sessioni per agente** (trovato dal test di parità): un join di ripresa aggiunge un token
  senza revocare i precedenti (tabella `agent_tokens`, migrazione 0002), perché lo stesso agente usa
  il `join` MCP e il token della CLI per `team wait`. `leave` li revoca tutti.
- **R3 verificato (Copilot CLI 1.0.117)**: Copilot riconosce il `.mcp.json` generato da `team init`, ma
  carica i server MCP di workspace solo se la cartella è fidata (`trustedFolders` in
  `~/.copilot/config.json`, o approvazione all'avvio). Da documentare in README e TEAM.md.
  Verifica con Claude Code e prova con agenti reali: ancora da fare (T082/T143).
