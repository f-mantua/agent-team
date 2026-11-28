---
description: "Task list per Team Messaging v1"
---

# Tasks: Team Messaging v1

**Input**: `specs/001-team-messaging/` — plan.md, spec.md, research.md, data-model.md, contracts/, quickstart.md

**Tests**: obbligatori, **TDD stretto** (constitution IV). Ogni coppia è `🔴 Test` → `🟢 Impl`:
il test si scrive per primo, si esegue e **si vede fallire**, poi si scrive il codice minimo per
farlo passare, poi refactor. Un task 🟢 non si inizia finché il suo 🔴 non è rosso.

## Formato: `- [ ] ID [P?] [Story?] [Corsia] Descrizione`

- **[P]**: parallelizzabile (file diversi, nessuna dipendenza da task incompleti)
- **[USn]**: user story di spec.md
- **Corsia** (chi lo fa, vedi plan.md "Piano di lavoro"):
  - **[CORE]** Fase A, sessione unica: dominio e servizi in `src/AgentTeam.Core`
  - **[API]** Track 🅰: `src/AgentTeam.Storage.Sqlite`, `src/AgentTeam.Server/Rest`, `Server/Auth`
  - **[MCP]** Track 🅱: `src/AgentTeam.Server/Mcp`
  - **[CLI]** Track 🅲: `src/AgentTeam.Cli`
  - **[E2E]** Fase C: `tests/AgentTeam.E2E.Tests`

Convenzione test: `tests/<Progetto>.Tests/<Area>/<Nome>Tests.cs`, xunit.v3. I servizi del Core si
testano con i repository in-memory e un `FakeClock`.

---

## Phase 1: Setup (infrastruttura condivisa)

- [x] T001 Creare `AgentTeam.slnx` con i progetti `src/AgentTeam.Contracts`, `src/AgentTeam.Core`, `src/AgentTeam.Storage.Sqlite`, `src/AgentTeam.Server`, `src/AgentTeam.Cli` e i test `tests/AgentTeam.{Core,Storage.Sqlite,Server,Cli,E2E}.Tests` con i riferimenti del plan.md
- [x] T002 [P] `Directory.Build.props`: net10.0, `Nullable` enable, `TreatWarningsAsErrors`, `LangVersion` latest, `ImplicitUsings`
- [x] T003 [P] `Directory.Packages.props` con le versioni di research.md R1 (gestione centralizzata dei pacchetti)
- [x] T004 [P] `.editorconfig` + verifica `dotnet format --verify-no-changes`
- [x] T005 [P] `scripts/check.sh`: `dotnet build -warnaserror && dotnet test` (gate di ogni merge)
- [x] T006 [P] `docs/protocol/v1.md`: spec normativa del protocollo (envelope, indirizzi, tipi, regole broadcast, consegna, errori) derivata da `contracts/`; copiare `contracts/message.schema.json` in `docs/protocol/message.schema.json`

---

## Phase 2: Foundational (prerequisiti bloccanti — Fase A)

**⚠️ Nessuna user story può iniziare prima della fine di questa fase.**

### Contracts

- [x] T007 [P] [CORE] Enum in `src/AgentTeam.Contracts/Enums.cs`: MessageType, Priority, AgentRole, CliKind, AgentStatus, TaskStatus, RefKind, BoardProvider (valori da data-model.md Message.type, Message.priority, Agent.role, Agent.cli_kind, Agent.status, Task.status, Ref.kind, Project.board_provider)
- [x] T008 [P] [CORE] `src/AgentTeam.Contracts/Errors.cs`: costanti `ErrorCodes` e `TeamErrorDto{code,message,details}` da contracts/errors.md
- [x] T009 [P] [CORE] DTO request/response di contracts/rest-api.md in `src/AgentTeam.Contracts/Dtos/` (un file per area: Projects, Agents, Messages, Tasks, Contracts, Reservations, Events)
- [x] T010 [P] [CORE] `src/AgentTeam.Contracts/Routes.cs` (path REST) e `McpToolNames.cs` (nomi da contracts/mcp-tools.md)
- [x] T011 [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Contracts/SerializationTests.cs`: JSON camelCase, enum come stringhe minuscole, round-trip di MessageDto; un MessageDto serializzato valida contro `docs/protocol/message.schema.json` (pacchetto test-only `JsonSchema.Net`)
- [x] T012 [CORE] 🟢 `src/AgentTeam.Contracts/TeamJson.cs`: `JsonSerializerOptions` condivise che fanno passare T011

### Primitive del Core

- [x] T013 [P] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Domain/PrimitivesTests.cs`: `Result<T>`/`TeamError`, generazione ULID ordinabile (`IIdGenerator`), `FakeClock`
- [x] T014 [CORE] 🟢 `src/AgentTeam.Core/Domain/Result.cs`, `Ids.cs`, `Abstractions/IClock.cs`, `IIdGenerator.cs`, `Testing/FakeClock.cs`
- [x] T015 [P] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Domain/NamesTests.cs`: regex e riservati per data-model.md Project.name, Team.name, Agent.name, Agent.role (riservati `all`, `human`, `lead` → `reserved_name`)
- [x] T016 [CORE] 🟢 `src/AgentTeam.Core/Domain/Names.cs`
- [x] T017 [P] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Domain/AddressTests.cs`: parsing di `nome`, `nome@team`, `@team`, `lead@team`, `human`, `@all`; indirizzi malformati → `validation_error` (data-model.md Message.to_raw)
- [x] T018 [CORE] 🟢 `src/AgentTeam.Core/Domain/Address.cs`
- [x] T019 [CORE] Interfacce in `src/AgentTeam.Core/Abstractions/`: `IProjectRepository`, `ITeamRepository`, `IAgentRepository`, `IMessageRepository`, `ITaskRepository`, `IContractRepository`, `IReservationRepository`, `IEventRepository`, `IUnitOfWork` (ogni metodo riceve `ProjectId`, eccetto `ListProjects`/`FindProjectByName`), `ITaskBoard`, `IInboxNotifier`, `IEventSink`, `ITokenService`
- [x] T020 [CORE] 🔴 Suite astratta di contratto dei repository `tests/AgentTeam.Core.Tests/RepositoryContracts/*ContractTests.cs` (CRUD, unicità per progetto, transazioni) eseguita contro gli in-memory
- [x] T021 [CORE] 🟢 Repository in-memory in `src/AgentTeam.Core/Testing/InMemory*.cs` che fanno passare T020
- [x] T022 [P] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/TokenServiceTests.cs`: token 32 byte base64url, salvato come hash SHA-256 (data-model.md Agent.token_hash), verifica
- [x] T023 [CORE] 🟢 `src/AgentTeam.Core/Services/TokenService.cs`
- [x] T024 [P] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/EventServiceTests.cs`: registra eventi con kind di data-model.md Event.kind, ordine per id, `after` cursor
- [x] T025 [CORE] 🟢 `src/AgentTeam.Core/Services/EventService.cs`
- [x] T026 [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/ProjectServiceInitTests.cs`: init crea progetto (id ULID, nome valido), team `default`, agente `human` e token; evento `project.initialized`
- [x] T027 [CORE] 🟢 `src/AgentTeam.Core/Services/ProjectService.cs` (Init, Get, List) (data-model.md Project.id, Project.name, Project.board_provider, Project.board_settings)

### Host, storage, CLI, MCP: scheletri

- [x] T028 [API] 🔴 Test `tests/AgentTeam.Server.Tests/Rest/HealthTests.cs` (WebApplicationFactory): `GET /api/v1/health` → `{status, version, protocolVersion}`; un `TeamError` lanciato da un endpoint di prova diventa `problem+json` con `code` e status di contracts/errors.md
- [x] T029 [API] 🟢 `src/AgentTeam.Server/ServerHost.cs` (DI, binding 127.0.0.1, porta configurabile), `Rest/ErrorMapping.cs`, `Rest/HealthEndpoints.cs`
- [x] T030 [API] 🔴 Test `tests/AgentTeam.Server.Tests/Rest/AuthTests.cs`: bearer valido → AgentContext; mancante/non valido → `unauthorized`; token di altro progetto → `forbidden_project`
- [x] T031 [API] 🟢 `src/AgentTeam.Server/Auth/BearerAuth.cs`
- [x] T032 [API] 🔴 Test `tests/AgentTeam.Server.Tests/Rest/ProjectsEndpointsTests.cs`: `POST /projects` → 201 con `humanToken`; `GET /projects`, `GET /projects/{pid}`
- [x] T033 [API] 🟢 `src/AgentTeam.Server/Rest/ProjectsEndpoints.cs`
- [x] T034 [API] 🔴 Test `tests/AgentTeam.Storage.Sqlite.Tests/MigrationsTests.cs`: al primo avvio crea `team.db` in data-dir, WAL attivo, `schema_migrations` = 1, tutte le tabelle di data-model.md con `project_id`; secondo avvio idempotente
- [x] T035 [API] 🟢 `src/AgentTeam.Storage.Sqlite/SqliteConnectionFactory.cs`, `MigrationRunner.cs`, `Migrations/0001_init.sql` (schema completo di data-model.md), `SqliteProjectRepository.cs`; eseguire la suite T020 per i progetti contro SQLite
- [x] T036 [CLI] 🔴 Test `tests/AgentTeam.Cli.Tests/ConfigTests.cs`: ricerca di `.team/config.json` risalendo le cartelle; `credentials.json` scritto con permessi 600 e letto per `(projectId, agente)`; `--as`/`TEAM_AGENT`/default `human`; `team --version`
- [x] T037 [CLI] 🟢 `src/AgentTeam.Cli/Program.cs`, `Config/ProjectConfig.cs`, `Config/CredentialStore.cs`, `Client/TeamApiClient.cs` (base), `Output/Printer.cs` (umano e `--json`)
- [x] T038 [MCP] 🔴 Test `tests/AgentTeam.Server.Tests/Mcp/McpConnectionTests.cs` (client `ModelContextProtocol`): connessione a `/mcp/{projectId}` in sessione stateful; projectId inesistente → errore `project_not_found`
- [x] T039 [MCP] 🟢 `src/AgentTeam.Server/Mcp/McpSetup.cs` (`AddMcpServer().WithHttpTransport(Stateful)`, `MapMcp("/mcp/{projectId}")`, risoluzione del progetto dalla route) e `Mcp/McpSession.cs` (legame sessione → agente)

**Checkpoint (gate del plan)**: Contracts e interfacce del Core congelati, commit + tag `contracts-v1`.

---

## Phase 3: User Story 1 — Passaggio di lavoro dev ↔ tester (P1) 🎯 MVP

**Goal**: due agenti si registrano, si scambiano handoff/bug, si risvegliano con `wait`, confermano.
**Independent Test**: quickstart.md §3; 5 giri senza perdite né duplicati (SC-002).

### Core
- [x] T040 [US1] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/AgentServiceTests.cs`: join nuovo; resume stesso nome/ruolo/team (nuovo token, inbox intatta); `agent_name_conflict` con ruolo/team diversi; nomi riservati; stato derivato `idle`/`busy`/`waiting`/`offline` dopo 10 min (FakeClock); leave; evento `agent.joined`
- [x] T041 [US1] [CORE] 🟢 `src/AgentTeam.Core/Services/AgentService.cs` (data-model.md Agent.name, Agent.role, Agent.cli_kind, Agent.status, Agent.last_seen_at)
- [x] T042 [US1] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/MessagingSendTests.cs`: risoluzione `nome`/`nome@team`/`human`; `recipient_not_found` senza salvare nulla; destinatari duplicati collassati; body > 64 KB → `message_too_large`; `thread` default = id; `replyTo` dello stesso progetto; idempotency key → stesso messaggio; messaggio+receipt+evento in una transazione; notifier segnalato per ogni destinatario
- [x] T043 [US1] [CORE] 🟢 `src/AgentTeam.Core/Services/MessagingService.cs` (Send) (data-model.md Message.to_raw, Message.type, Message.thread, Message.reply_to, Message.priority, Message.body, Message.refs, Message.idempotency_key, Receipt)
- [x] T044 [US1] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/InboxTests.cs`: ordine directive → urgent → high → normal → low → id; solo non confermati di default; `deliveredAt` impostato alla prima lettura; ack singolo e multiplo idempotente; il mittente vede le receipt
- [x] T045 [US1] [CORE] 🟢 Inbox, Ack, GetMessage in `MessagingService.cs` (data-model.md Receipt.delivered_at, Receipt.acked_at)
- [x] T046 [US1] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/WaitTests.cs`: ritorno immediato se ci sono non confermati; sblocco all'arrivo di un messaggio entro 200 ms; timeout → vuoto; cancellazione senza ack; stato `waiting` durante l'attesa
- [x] T047 [US1] [CORE] 🟢 `src/AgentTeam.Core/Services/InboxNotifier.cs` (TaskCompletionSource per agente) e `MessagingService.WaitAsync`
- [x] T048 [US1] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/ThreadTests.cs`: storia del thread in ordine cronologico, solo nel progetto
- [x] T049 [US1] [CORE] 🟢 `MessagingService.GetThread`

### Track 🅰 Storage + REST
- [x] T050 [P] [US1] [API] 🔴 Eseguire la suite T020 (team, agenti, messaggi, receipt, eventi) contro SQLite in `tests/AgentTeam.Storage.Sqlite.Tests/` → rossa
- [x] T051 [US1] [API] 🟢 `src/AgentTeam.Storage.Sqlite/` `SqliteTeamRepository`, `SqliteAgentRepository`, `SqliteMessageRepository` (receipt incluse), `SqliteEventRepository`, `SqliteUnitOfWork` (writer serializzato, research.md R6)
- [x] T052 [P] [US1] [API] 🔴 Contract test `tests/AgentTeam.Server.Tests/Rest/AgentsEndpointsTests.cs`: join (resumed), agents, me, status, leave
- [x] T053 [US1] [API] 🟢 `src/AgentTeam.Server/Rest/AgentsEndpoints.cs`
- [x] T054 [P] [US1] [API] 🔴 Contract test `tests/AgentTeam.Server.Tests/Rest/MessagesEndpointsTests.cs`: send 201/200 idempotente, inbox, ack, get message, thread; `wait` → 200 entro 2 s dall'invio, 204 al timeout, `timeoutSeconds` fuori 1–120 → `validation_error`
- [x] T055 [US1] [API] 🟢 `src/AgentTeam.Server/Rest/MessagesEndpoints.cs`

### Track 🅱 MCP
- [x] T056 [P] [US1] [MCP] 🔴 Contract test `tests/AgentTeam.Server.Tests/Mcp/MessagingToolsTests.cs`: `join` lega la sessione; tool senza join → `not_joined`; `whoami`, `list_members`, `set_status`, `send_message`, `read_inbox`, `ack_messages`, `get_thread`; `wait_for_messages` (max 60 s)
- [x] T057 [US1] [MCP] 🟢 `src/AgentTeam.Server/Mcp/AgentTools.cs`, `Mcp/MessagingTools.cs`

### Track 🅲 CLI
- [x] T058 [P] [US1] [CLI] 🔴 Test `tests/AgentTeam.Cli.Tests/MessagingCommandsTests.cs` (contro ServerHost di test): `join` salva il token; `send` con `--type`, `--thread`, `--reply-to`, `--priority`, `--ref kind:value[:pushed]`, `--key`; `inbox` in formato umano (contracts/cli.md) e `--json`; `ack <id>`/`--all`; `thread`; `members`, `busy`, `idle`, `leave`
- [x] T059 [US1] [CLI] 🟢 `src/AgentTeam.Cli/Commands/AgentCommands.cs`, `Commands/MessageCommands.cs`
- [x] T060 [P] [US1] [CLI] 🔴 Test `tests/AgentTeam.Cli.Tests/WaitCommandTests.cs`: `wait` esce 0 e stampa i messaggi; exit 10 al timeout totale con long-poll ripetuti; server giù → exit 20 `server_unreachable` in < 3 s; nessun ack implicito
- [x] T061 [US1] [CLI] 🟢 `src/AgentTeam.Cli/Commands/WaitCommand.cs`

### Integrazione
- [x] T062 [US1] [E2E] 🔴 Test `tests/AgentTeam.E2E.Tests/DevTesterScenarioTests.cs`: server Kestrel reale + SQLite temporaneo, dev e tester via CLI, 5 giri handoff → bug → handoff, zero perdite/duplicati, ordine nel thread (SC-002)
- [x] T063 [US1] [E2E] 🟢 Correggere ciò che T062 fa emergere

**Checkpoint**: MVP utilizzabile dal terminale.

---

## Phase 4: User Story 2 — L'umano interviene (P1)

**Goal**: vista in tempo reale, direttive prioritarie, domande con risposta.
**Independent Test**: quickstart.md §4.

### Core
- [x] T064 [US2] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/QuestionTests.cs`: `ask` invia `question` e ritorna con l'`answer` (`replyTo` = id domanda) o al timeout; `answer` a un id che non è una domanda → `validation_error`
- [x] T065 [US2] [CORE] 🟢 `src/AgentTeam.Core/Services/QuestionService.cs`
- [x] T066 [US2] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/EventStreamTests.cs`: sottoscrizione con filtri team/agent/thread/type; ripresa da `Last-Event-ID`; `message.sent` include il messaggio
- [x] T067 [US2] [CORE] 🟢 `src/AgentTeam.Core/Services/EventStream.cs` (implementa `IEventSink` con canali per sottoscrittore)

### Track 🅰
- [x] T068 [P] [US2] [API] 🔴 Contract test `tests/AgentTeam.Server.Tests/Rest/QuestionsAndEventsTests.cs`: `POST questions` 200/202; `GET events`; `GET events/stream` SSE riceve un messaggio entro 2 s (SC-008) e riprende con `Last-Event-ID`
- [x] T069 [US2] [API] 🟢 `src/AgentTeam.Server/Rest/QuestionsEndpoints.cs`, `Rest/EventsEndpoints.cs`

### Track 🅱
- [x] T070 [P] [US2] [MCP] 🔴 Contract test `tests/AgentTeam.Server.Tests/Mcp/QuestionToolsTests.cs`: `ask` (≤ 60 s), `answer`
- [x] T071 [US2] [MCP] 🟢 `src/AgentTeam.Server/Mcp/QuestionTools.cs`

### Track 🅲
- [x] T072 [P] [US2] [CLI] 🔴 Test `tests/AgentTeam.Cli.Tests/HumanCommandsTests.cs`: identità default `human`; `send --type directive`; `ask --wait` stampa la risposta; `answer`; `watch` con filtri stampa gli eventi in streaming
- [x] T073 [US2] [CLI] 🟢 `src/AgentTeam.Cli/Commands/QuestionCommands.cs`, `Commands/WatchCommand.cs`

### Integrazione
- [ ] T074 [US2] [E2E] 🔴 Test `tests/AgentTeam.E2E.Tests/HumanScenarioTests.cs`: watch vede tutto il traffico; directive prima nell'inbox; ask/answer
- [ ] T075 [US2] [E2E] 🟢 Correzioni

---

## Phase 5: User Story 3 — Strumenti nativi e parità (P1)

**Goal**: stesse operazioni e stessi errori da REST, MCP e CLI; collegamento automatico delle CLI.
**Independent Test**: quickstart.md §8; test di parità (SC-006).

- [x] T076 [US3] [MCP] 🔴 Test `tests/AgentTeam.Server.Tests/Mcp/ToolCatalogTests.cs`: `tools/list` contiene tutti i nomi di `McpToolNames` con descrizione e schema dei parametri; parametro non valido (es. `type` inesistente) → `isError` con `validation_error` e niente salvato; le *server instructions* riassumono le regole di TEAM.md
- [x] T077 [US3] [MCP] 🟢 `src/AgentTeam.Server/Mcp/ServerInstructions.cs`, descrizioni dei tool, mappatura errori `Mcp/McpErrors.cs`
- [x] T078 [US3] [CLI] 🔴 Test `tests/AgentTeam.Cli.Tests/InitCommandTests.cs`: `init` crea `.team/config.json` (contracts/cli.md), `.mcp.json` con voce `agent-team` vincolata al progetto e merge senza toccare altre voci, `TEAM.md`; salva il token `human`
- [x] T079 [US3] [CLI] 🟢 `src/AgentTeam.Cli/Commands/InitCommand.cs`, `Templates/TEAM.md` (regole: join, send a fine passo, inbox tra i passi, directive prima, `team wait` in background, rispondere all'umano e poi riprendere il ruolo, push prima di un handoff, broadcast solo al proprio team)
- [ ] T080 [US3] [E2E] 🔴 Test di parità `tests/AgentTeam.E2E.Tests/ParityTests.cs`: per ogni operazione di contracts/ (successo ed errore) confronto di risultato e `code` tra REST, MCP e CLI `--json`
- [ ] T081 [US3] [E2E] 🟢 Allineare le discrepanze trovate
- [ ] T082 [US3] Verifica manuale (research.md R3): Copilot CLI e Claude Code vedono `agent-team` da `.mcp.json`; se Copilot non accetta lo schema, aggiungere test + scrittura di `.github/mcp.json` in `InitCommand`

---

## Phase 6: User Story 8 — Più progetti, board come parametro (P2)

**Goal**: più progetti isolati sulla stessa istanza, board configurata all'init.
**Independent Test**: quickstart.md §2 + isolamento (SC-009, SC-010).

### Core
- [x] T083 [US8] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/ProjectIsolationTests.cs`: due progetti con team e agenti omonimi; ogni operazione di ogni servizio nel progetto A non vede né modifica dati di B
- [x] T084 [US8] [CORE] 🟢 Correzioni nei servizi (contesto di progetto obbligatorio ovunque)
- [x] T085 [US8] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/ProjectNamingAndBoardTests.cs`: nome duplicato (case-insensitive) → `project_name_conflict` con `suggestion`; cambio board; `ITaskBoard` risolto dal provider del progetto (`local`); provider sconosciuto → `validation_error`
- [x] T086 [US8] [CORE] 🟢 `ProjectService` (naming, UpdateBoard), `src/AgentTeam.Core/Boards/TaskBoardResolver.cs` (data-model.md Project.name, Project.board_provider, Project.board_settings)

### Track 🅰
- [x] T087 [P] [US8] [API] 🔴 Test `tests/AgentTeam.Storage.Sqlite.Tests/IsolationTests.cs`: la stessa suite di T083 su SQLite (SC-009)
- [x] T088 [US8] [API] 🟢 Correzioni nei repository SQLite
- [x] T089 [P] [US8] [API] 🔴 Contract test `tests/AgentTeam.Server.Tests/Rest/ProjectBoardEndpointsTests.cs`: `409` con suggerimento; `PATCH board`; token di A su route di B → `forbidden_project`
- [x] T090 [US8] [API] 🟢 `ProjectsEndpoints.cs` (board, conflitti)

### Track 🅱
- [x] T091 [P] [US8] [MCP] 🔴 Test `tests/AgentTeam.Server.Tests/Mcp/McpIsolationTests.cs`: una sessione su `/mcp/A` non vede dati di B; join con token di B su `/mcp/A` rifiutato
- [x] T092 [US8] [MCP] 🟢 Correzioni in `McpSetup.cs`/`McpSession.cs`

### Track 🅲
- [x] T093 [P] [US8] [CLI] 🔴 Test `tests/AgentTeam.Cli.Tests/ProjectCommandsTests.cs`: `init --name --board local`; conflitto mostra il suggerimento; `projects`; `status`; `--project` override; fuori da un progetto → `project_not_found`; da sottocartella usa il progetto giusto
- [x] T094 [US8] [CLI] 🟢 `src/AgentTeam.Cli/Commands/ProjectCommands.cs`
- [x] T095 [US8] [E2E] 🔴 Test `tests/AgentTeam.E2E.Tests/MultiProjectTests.cs`: due progetti con 2 e 3 agenti omonimi, traffico in parallelo, zero incroci; `init` < 1 min (SC-010)
- [x] T096 [US8] [E2E] 🟢 Correzioni

---

## Phase 7: User Story 4 — Tech lead e task board (P2)

**Goal**: task con stati, assegnazioni, presa in carico atomica, notifiche al lead.
**Independent Test**: quickstart.md §5 (task).

### Core
- [x] T097 [US4] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/TaskServiceTests.cs`: create con `number` progressivo `T-n`; assegnazione → messaggio `task`; dipendenze; `externalId`/`externalUrl`; transizioni ammesse e `invalid_transition` (diagramma in data-model.md Task); `blocked` senza motivo → `validation_error`; `blocked`/`review` → messaggio `status` al lead o a `human`; storico; `version_conflict`
- [x] T098 [US4] [CORE] 🟢 `src/AgentTeam.Core/Services/TaskService.cs`, `src/AgentTeam.Core/Boards/LocalTaskBoard.cs` (data-model.md Task.number, Task.title, Task.description, Task.status, Task.assignee, Task.refs, Task.external_id, Task.external_url, Task.version)
- [x] T099 [US4] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/TaskClaimConcurrencyTests.cs`: 10 claim concorrenti sullo stesso task libero → uno vince, 9 `task_already_claimed` con `assignee`
- [x] T100 [US4] [CORE] 🟢 Claim atomico nei repository in-memory e nel servizio

### Track 🅰
- [x] T101 [P] [US4] [API] 🔴 Suite T020 (task, dipendenze, storico) + T099 contro SQLite
- [x] T102 [US4] [API] 🟢 `src/AgentTeam.Storage.Sqlite/SqliteTaskRepository.cs` (`UPDATE ... WHERE assignee IS NULL AND version = ?`)
- [x] T103 [P] [US4] [API] 🔴 Contract test `tests/AgentTeam.Server.Tests/Rest/TasksEndpointsTests.cs`: create, list con filtri, get per id e `T-n`, claim 409, assign, status
- [x] T104 [US4] [API] 🟢 `src/AgentTeam.Server/Rest/TasksEndpoints.cs`

### Track 🅱
- [x] T105 [P] [US4] [MCP] 🔴 Contract test `tests/AgentTeam.Server.Tests/Mcp/TaskToolsTests.cs`: `list_tasks`, `get_task`, `create_task`, `claim_task`, `assign_task`, `update_task_status`
- [x] T106 [US4] [MCP] 🟢 `src/AgentTeam.Server/Mcp/TaskTools.cs`

### Track 🅲
- [x] T107 [P] [US4] [CLI] 🔴 Test `tests/AgentTeam.Cli.Tests/TaskCommandsTests.cs`: `board`, `task add/show/claim/assign/move`
- [x] T108 [US4] [CLI] 🟢 `src/AgentTeam.Cli/Commands/TaskCommands.cs`
- [ ] T109 [US4] [E2E] 🔴 Test `tests/AgentTeam.E2E.Tests/LeadBoardScenarioTests.cs`: il lead crea 3 task, due agenti fanno claim concorrente, blocked notifica il lead
- [ ] T110 [US4] [E2E] 🟢 Correzioni

---

## Phase 8: User Story 5 — Contratti condivisi (P2)

**Goal**: pubblicazione versionata e notifiche agli iscritti.
**Independent Test**: quickstart.md §5 (contratti).

- [x] T111 [US5] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/ContractServiceTests.cs`: prima pubblicazione v1, poi v2; versioni vecchie leggibili e immutabili; > 256 KB → `message_too_large`; iscrizione/disiscrizione; a ogni versione messaggio `contract` agli iscritti (non all'autore) con `refs` `contract:nome@n`; `contract_not_found`
- [x] T112 [US5] [CORE] 🟢 `src/AgentTeam.Core/Services/ContractService.cs` (data-model.md Contract, contract_versions.content, contract_subscriptions)
- [x] T113 [P] [US5] [API] 🔴 Suite T020 (contratti) contro SQLite + contract test `tests/AgentTeam.Server.Tests/Rest/ContractsEndpointsTests.cs`
- [x] T114 [US5] [API] 🟢 `src/AgentTeam.Storage.Sqlite/SqliteContractRepository.cs`, `src/AgentTeam.Server/Rest/ContractsEndpoints.cs`
- [x] T115 [P] [US5] [MCP] 🔴 Contract test `tests/AgentTeam.Server.Tests/Mcp/ContractToolsTests.cs`
- [x] T116 [US5] [MCP] 🟢 `src/AgentTeam.Server/Mcp/ContractTools.cs`
- [x] T117 [P] [US5] [CLI] 🔴 Test `tests/AgentTeam.Cli.Tests/ContractCommandsTests.cs`: `contract publish <nome> <file>`, `show --version`, `list`, `subscribe`
- [x] T118 [US5] [CLI] 🟢 `src/AgentTeam.Cli/Commands/ContractCommands.cs`

---

## Phase 9: User Story 6 — Prenotazione file (P3)

**Goal**: prenotazioni advisory con conflitti espliciti.
**Independent Test**: quickstart.md §5 (prenotazioni).

- [x] T119 [US6] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/ReservationServiceTests.cs`: algoritmo di sovrapposizione di research.md R10 (casi: `src/auth/**` vs `src/auth/login.cs`, `src/a/**` vs `src/b/**`, pattern identici); scadenza default 120 min; rilascio solo proprietario o `human`; conflitto con `agent, patterns, expiresAt`; eventi
- [x] T120 [US6] [CORE] 🟢 `src/AgentTeam.Core/Services/ReservationService.cs`, `Domain/PatternOverlap.cs` (data-model.md FileReservation.patterns, FileReservation.expires_at, FileReservation.released_at)
- [x] T121 [P] [US6] [API] 🔴 Suite T020 (prenotazioni) contro SQLite + contract test `tests/AgentTeam.Server.Tests/Rest/ReservationsEndpointsTests.cs`
- [x] T122 [US6] [API] 🟢 `src/AgentTeam.Storage.Sqlite/SqliteReservationRepository.cs`, `src/AgentTeam.Server/Rest/ReservationsEndpoints.cs`
- [x] T123 [P] [US6] [MCP] 🔴 Contract test `tests/AgentTeam.Server.Tests/Mcp/ReservationToolsTests.cs`
- [x] T124 [US6] [MCP] 🟢 `src/AgentTeam.Server/Mcp/ReservationTools.cs`
- [x] T125 [P] [US6] [CLI] 🔴 Test `tests/AgentTeam.Cli.Tests/ReservationCommandsTests.cs`: `reserve`, `release`, `reservations`
- [x] T126 [US6] [CLI] 🟢 `src/AgentTeam.Cli/Commands/ReservationCommands.cs`

---

## Phase 10: User Story 7 — Più team e broadcast (P3)

**Goal**: team multipli, `@team`, `lead@team`, `@all` con le regole di broadcast.
**Independent Test**: quickstart.md §6.

- [x] T127 [US7] [CORE] 🔴 Test `tests/AgentTeam.Core.Tests/Services/BroadcastTests.cs`: creazione team con lead; `@<proprio team>` consentito a tutti (escluso il mittente); `@<altro team>` e `@all` solo `human`/`lead`, altrimenti `broadcast_forbidden`; `lead@team` senza lead → `recipient_not_found`; `@all` copre tutti i team del progetto e nessun altro progetto
- [x] T128 [US7] [CORE] 🟢 `src/AgentTeam.Core/Services/TeamService.cs`, regole broadcast in `MessagingService` (data-model.md Team.lead_agent, Message.to_raw)
- [x] T129 [P] [US7] [API] 🔴 Contract test `tests/AgentTeam.Server.Tests/Rest/TeamsEndpointsTests.cs` + `broadcast_forbidden` su `POST messages`
- [x] T130 [US7] [API] 🟢 `src/AgentTeam.Server/Rest/TeamsEndpoints.cs`
- [x] T131 [P] [US7] [MCP] 🔴 Test `tests/AgentTeam.Server.Tests/Mcp/BroadcastToolsTests.cs`: `send_message` a `@all` da dev → `broadcast_forbidden`
- [x] T132 [US7] [MCP] 🟢 Mappatura errore e descrizione del tool
- [x] T133 [P] [US7] [CLI] 🔴 Test `tests/AgentTeam.Cli.Tests/TeamCommandsTests.cs`: `team create --lead`, `join --team`, `send @all` da human
- [x] T134 [US7] [CLI] 🟢 `src/AgentTeam.Cli/Commands/TeamCommands.cs`
- [ ] T135 [US7] [E2E] 🔴 Test `tests/AgentTeam.E2E.Tests/MultiTeamScenarioTests.cs` (scenario di quickstart.md §6)
- [ ] T136 [US7] [E2E] 🟢 Correzioni

---

## Phase 11: Polish & trasversali (Fase C)

- [x] T137 [E2E] 🔴 Test `tests/AgentTeam.E2E.Tests/RestartTests.cs`: arresto del server con un `wait` aperto → la CLI termina con errore recuperabile; al riavvio messaggi, task, contratti intatti (SC-003)
- [x] T138 [E2E] 🟢 Correzioni (shutdown pulito dei long-poll)
- [x] T139 [P] [E2E] 🔴 Test di carico `tests/AgentTeam.E2E.Tests/LoadTests.cs`: 20 agenti in attesa, consegna p95 < 2 s (SC-001, SC-007)
- [x] T140 [E2E] 🟢 Ottimizzazioni se necessarie
- [x] T141 [P] [CLI] `team serve` (opzioni `--port`, `--data-dir`) e packaging `dotnet pack` come tool `team`; test di installazione locale da `./nupkg`
- [ ] T142 [P] `README.md`: cos'è, installazione, quickstart breve, link a `docs/protocol/v1.md`
- [ ] T143 Eseguire `quickstart.md` per intero, compresa la prova reale con Copilot CLI + Claude Code (SC-004, SC-005), e annotare gli esiti
- [ ] T144 Rimuovere il Sync Impact Report dalla constitution prima del merge su `main`

---

## Dependencies & Execution Order

### Corrispondenza con le fasi del plan
- **Fase A (una sessione, sequenziale)**: Phase 1 → Phase 2 (T001–T039; T028–T039 possono andare ai track) → tutti i task **[CORE]** delle Phase 3–10 in ordine di story.
- **Fase B (tre sessioni in parallelo, worktree separati)**: dopo il gate `contracts-v1`
  - 🅰 `001-track-api`: tutti i task **[API]** in ordine di story
  - 🅱 `001-track-mcp`: tutti i task **[MCP]** in ordine di story
  - 🅲 `001-track-cli`: tutti i task **[CLI]** in ordine di story
  - Un task di un track per la story N richiede i task [CORE] della story N completati.
    Si può quindi avviare la Fase B appena è finito il Core di US1, mentre la Fase A continua
    sulle story successive (pipeline).
  - MCP e CLI lavorano con i repository in-memory finché 🅰 non ha unito SQLite.
- **Fase C (sequenziale)**: merge 🅰 → 🅱 → 🅲, poi i task **[E2E]** e la Phase 11.

### Dipendenze tra story
- US1 è la base di tutte (agenti, messaggi).
- US2, US3 dipendono da US1. US8 dipende da US1. US4 dipende da US1 e US8 (board).
- US5, US6, US7 dipendono solo da US1.

### Dentro ogni story
🔴 test → 🟢 impl; Core → adapter (API/MCP/CLI) → E2E.

## Parallel Example: User Story 1

```text
# Dopo T040–T049 [CORE]:
Sessione 🅰: T050 → T051, T052 → T053, T054 → T055
Sessione 🅱: T056 → T057
Sessione 🅲: T058 → T059, T060 → T061
# Poi Fase C: T062 → T063
```

## Implementation Strategy

1. **MVP**: Phase 1, Phase 2, Phase 3 (US1) → `team` dal terminale funziona per dev ↔ tester.
2. Aggiungere US2 e US3 → uso reale con l'umano e con Copilot/Claude via MCP.
3. US8 → più progetti; poi US4, US5, US6, US7.
4. Ogni checkpoint: `scripts/check.sh` verde, commit, demo dal quickstart.
