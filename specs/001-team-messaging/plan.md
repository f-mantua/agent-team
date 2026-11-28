# Implementation Plan: Team Messaging v1

**Branch**: `001-team-messaging` | **Date**: 2026-11-28 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `/specs/001-team-messaging/spec.md`

## Summary

Protocollo e strumenti per far collaborare agenti di CLI diverse sulla stessa macchina. Un unico
processo .NET (`team serve`) ospita il Core di dominio, una REST API locale e un server MCP
(Streamable HTTP, un endpoint per progetto), con un database SQLite unico per istanza che contiene
più progetti isolati. La CLI `team` (dotnet tool) è il client per l'umano e per gli agenti
(soprattutto `team wait` in background per il risveglio). `team init` collega un progetto:
genera configurazione, `.mcp.json` per Copilot/Claude e `TEAM.md` con le regole per gli agenti.
Dettagli delle scelte in [research.md](research.md).

## Technical Context

**Language/Version**: C# 14 / .NET 10 (SDK 10.0.404)

**Primary Dependencies**: ASP.NET Core 10 Minimal API, ModelContextProtocol.AspNetCore 2.4.0,
Microsoft.Data.Sqlite 10.0.15, System.CommandLine 3.0.0, Ulid 1.4.1,
Microsoft.Extensions.FileSystemGlobbing 10.0.x

**Storage**: SQLite (WAL) in `~/.agent-team/team.db`, unico per istanza, multi-progetto,
migrazioni SQL embedded

**Testing**: xunit.v3, Microsoft.AspNetCore.Mvc.Testing (WebApplicationFactory), client
ModelContextProtocol per i test MCP

**Target Platform**: Linux (incl. WSL2), Windows, macOS; server solo su 127.0.0.1

**Project Type**: servizio locale (REST + MCP) + CLI + libreria di dominio

**Performance Goals**: consegna a un agente in attesa < 2 s p95 (obiettivo interno < 200 ms);
20 agenti contemporanei per istanza

**Constraints**: nessun servizio esterno; `team` fallisce in < 3 s se il server non risponde;
nessuna perdita di messaggi al riavvio; body ≤ 64 KB

**Scale/Scope**: ~10 progetti per istanza, ~20 agenti attivi, ~100k messaggi senza degrado;
~24 tool MCP, ~35 endpoint REST, ~30 comandi CLI

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Principio | Verifica | Esito |
|---|---|---|
| I. Protocol-First | Envelope in `contracts/message.schema.json` con `protocolVersion`; da copiare in `docs/protocol/` come spec normativa nella fase Setup | ✅ |
| II. Un Core, adapter sottili | Logica in `AgentTeam.Core`; REST/MCP/CLI mappano DTO ↔ servizi; unico writer = server | ✅ |
| III. Agent-Agnostic | Ogni operazione = comando CLI + tool MCP; `team wait` senza hook; `TEAM.md` generico | ✅ |
| IV. TDD e Contract Test | TDD stretto (red → green → refactor), unit Core, contract test per ogni endpoint e tool, test parità REST/MCP/CLI, e2e scenari | ✅ |
| V. Local-First e Semplicità | SQLite locale, loopback, board `local`; GitHub solo come provider futuro dietro `ITaskBoard` | ✅ |
| VI. Durabilità e Osservabilità | Messaggi append-only, receipt separati, ULID, idempotency key, tabella eventi + SSE | ✅ |
| VII. Umano al Comando | `human` in ogni team, `directive` in testa all'inbox, `team watch`, sessioni agenti interattive | ✅ |
| Vincoli tecnici | .NET 10, Minimal API, SDK MCP ufficiale, SQLite WAL, System.CommandLine, xUnit | ✅ |
| Flusso di sviluppo | `AgentTeam.Contracts` + interfacce Core committati prima del lavoro parallelo (Fase A) | ✅ |

**Post-design re-check**: nessuna violazione. La CLI referenzia il progetto Server solo per il
comando `serve` (stesso pacchetto installabile): non introduce logica nella CLI.

## Project Structure

### Documentation (this feature)

```text
specs/001-team-messaging/
├── plan.md
├── research.md
├── data-model.md
├── quickstart.md
├── contracts/
│   ├── message.schema.json
│   ├── rest-api.md
│   ├── mcp-tools.md
│   ├── cli.md
│   └── errors.md
└── tasks.md             # /speckit-tasks
```

### Source Code (repository root)

```text
AgentTeam.slnx
Directory.Build.props          # net10.0, Nullable, TreatWarningsAsErrors, LangVersion latest
Directory.Packages.props       # versioni centralizzate
docs/protocol/                 # spec normativa del protocollo (envelope, tipi, indirizzi, consegna)
src/
├── AgentTeam.Contracts/       # DTO, enum, codici errore, route REST, nomi tool MCP — zero dipendenze
├── AgentTeam.Core/
│   ├── Domain/                # ProjectId, Address, Message, Task, Contract, Reservation, ...
│   ├── Abstractions/          # IProjectRepository, IMessageRepository, ..., ITaskBoard,
│   │                          # IInboxNotifier, IEventSink, IClock, IIdGenerator
│   ├── Services/              # ProjectService, AgentService, MessagingService, TaskService,
│   │                          # ContractService, ReservationService, EventService
│   ├── Boards/LocalTaskBoard.cs
│   └── Testing/InMemory*      # repository in-memory (usati dai test e dai track paralleli)
├── AgentTeam.Storage.Sqlite/  # repository SQLite, migrazioni embedded (Migrations/0001_init.sql)
├── AgentTeam.Server/
│   ├── Program.cs / ServerHost.cs   # host riusabile (anche da `team serve` e dai test)
│   ├── Auth/                  # bearer token → AgentContext
│   ├── Rest/                  # endpoint Minimal API per area (Projects, Agents, Messages, ...)
│   └── Mcp/                   # tool MCP per area + server instructions
└── AgentTeam.Cli/
    ├── Commands/              # System.CommandLine, un file per gruppo
    ├── Client/TeamApiClient.cs     # HttpClient tipizzato sui DTO di Contracts
    ├── Config/                # ricerca .team/config.json, credentials.json
    ├── Output/                # formattazione umana / --json
    └── Templates/TEAM.md
tests/
├── AgentTeam.Core.Tests/            # unit, con repository in-memory
├── AgentTeam.Storage.Sqlite.Tests/  # repository, migrazioni, isolamento tra progetti
├── AgentTeam.Server.Tests/          # contract REST + contract MCP + parità REST/MCP
├── AgentTeam.Cli.Tests/             # comandi contro server di test, exit code, output
└── AgentTeam.E2E.Tests/             # scenari US1–US8 multi-agente, riavvio
```

**Structure Decision**: soluzione .NET a più progetti come sopra. `Contracts` e `Core` sono la base
comune; `Storage.Sqlite`, `Server/Rest`, `Server/Mcp`, `Cli` sono adapter indipendenti e possono
essere sviluppati in parallelo dopo la Fase A.

## Piano di lavoro e parallelismo

**Fase A — fondamenta (sequenziale, una sessione)**
1. Scheletro soluzione, `Directory.*.props`, CI locale (`dotnet build -warnaserror && dotnet test`).
2. `docs/protocol/v1.md` dalla spec + `contracts/`.
3. `AgentTeam.Contracts` completo (DTO, enum, errori, route, nomi tool).
4. `AgentTeam.Core`: dominio, interfacce, servizi completi con repository in-memory e unit test
   (è la logica: indirizzi, inbox, idempotenza, claim atomico, transizioni, contratti,
   prenotazioni, notifier).
5. `ServerHost` minimale (DI + `/health`) per definire dove si agganciano REST e MCP.
Gate: Contracts e interfacce Core congelati e committati su `main` del branch feature.

**Fase B — tre track in parallelo (git worktree/branch separati)**

| Track | Branch | Tocca solo | Dipende da |
|---|---|---|---|
| 🅰 Storage + REST | `001-track-api` | `Storage.Sqlite/`, `Server/Rest/`, `Server/Auth/`, relativi test | Contracts, Core |
| 🅱 MCP | `001-track-mcp` | `Server/Mcp/`, test MCP | Contracts, Core (usa repo in-memory finché 🅰 non è unito) |
| 🅲 CLI | `001-track-cli` | `Cli/`, test CLI | Contracts (contro REST: usa `ServerHost` con repo in-memory) |

Regole: un track non modifica `Contracts`/`Core` senza avvisare gli altri (constitution); il
coordinamento durante la Fase B avviene col metodo file-based attuale dell'utente.

**Fase C — integrazione (sequenziale)**: merge 🅰 → 🅱 → 🅲, test di parità REST/MCP/CLI, e2e
US1–US8, riavvio, quickstart manuale con Copilot + Claude Code.

## Complexity Tracking

Nessuna violazione della constitution da giustificare.
