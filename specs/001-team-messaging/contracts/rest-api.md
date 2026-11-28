# REST API v1

Base: `http://127.0.0.1:5199/api/v1`. JSON camelCase. Auth: `Authorization: Bearer <token>` su
tutti gli endpoint `projects/{projectId}/...` tranne `join`. Il token determina l'agente chiamante
("me"). Errori: vedi `errors.md`. DTO: nomi tra parentesi, definiti in `AgentTeam.Contracts`.

## Istanza e progetti

| Metodo | Path | Body → Risposta | Note |
|---|---|---|---|
| GET | `/health` | → `{status, version, protocolVersion}` | senza auth |
| POST | `/projects` | `InitProjectRequest{name, rootPath, board{provider, settings}}` → `201 InitProjectResponse{project, humanToken}` | senza auth; crea anche team `default` e agente `human`; `409 project_name_conflict` con `suggestion` |
| GET | `/projects` | → `ProjectSummary[]` | senza auth (solo loopback in v1) |
| GET | `/projects/{projectId}` | → `ProjectDto` | |
| PATCH | `/projects/{projectId}/board` | `BoardConfig` → `ProjectDto` | cambio provider |

## Team e agenti

| Metodo | Path | Body → Risposta | Note |
|---|---|---|---|
| POST | `/projects/{pid}/teams` | `{name, lead?}` → `201 TeamDto` | |
| GET | `/projects/{pid}/teams` | → `TeamDto[]` (con membri e stato) | |
| PUT | `/projects/{pid}/teams/{team}/lead` | `SetTeamLeadRequest{lead}` → `TeamDto` | solo `human` o un `lead`; `lead: null` lo rimuove |
| POST | `/projects/{pid}/agents/join` | `JoinRequest{name, team?, role, cliKind}` → `JoinResponse{agent, token, resumed}` | senza auth; resume se nome esiste con stesso ruolo/team |
| GET | `/projects/{pid}/agents` | `?team=` → `AgentDto[]` | |
| GET | `/projects/{pid}/agents/me` | → `AgentDto` | |
| PUT | `/projects/{pid}/agents/me/status` | `{status: idle\|busy}` → `AgentDto` | |
| POST | `/projects/{pid}/agents/me/leave` | → `204` | |

## Messaggi

| Metodo | Path | Body → Risposta | Note |
|---|---|---|---|
| POST | `/projects/{pid}/messages` | `SendMessageRequest{to[], type, body, thread?, replyTo?, priority?, refs?, idempotencyKey?}` → `201 MessageDto` | `200` + stesso messaggio se idempotencyKey già visto |
| GET | `/projects/{pid}/inbox` | `?unackedOnly=true&limit=50&ack=false` → `MessageDto[]` (con `receipt`) | ordine FR-011; marca `deliveredAt`; `ack=true` conferma anche i messaggi restituiti |
| GET | `/projects/{pid}/inbox/wait` | `?timeoutSeconds=60` (1–120) → `200 MessageDto[]` \| `204` | long-poll; si sveglia solo per messaggi mai consegnati e restituisce solo quelli; nessun ack implicito; `503 server_unreachable` se il server si arresta durante l'attesa |
| POST | `/projects/{pid}/messages/{id}/ack` | → `204` | idempotente |
| POST | `/projects/{pid}/messages/ack` | `{ids[]}` → `204` | |
| GET | `/projects/{pid}/messages/{id}` | → `MessageDto` (+ `receipts[]` se mittente) | |
| GET | `/projects/{pid}/threads/{thread}` | → `MessageDto[]` cronologico | |
| POST | `/projects/{pid}/questions` | `AskRequest{to, body, thread?, timeoutSeconds (1–120)}` → `200 {question, answer}` \| `202 {question}` se timeout | la risposta è un `answer` con `replyTo = question.id` |

## Task board

| Metodo | Path | Body → Risposta | Note |
|---|---|---|---|
| POST | `/projects/{pid}/tasks` | `CreateTaskRequest{title, description?, assignee?, team?, dependsOn?[], refs?, externalId?, externalUrl?}` → `201 TaskDto` | |
| GET | `/projects/{pid}/tasks` | `?status=&assignee=&team=&mine=true` → `TaskDto[]` | |
| GET | `/projects/{pid}/tasks/{idOrNumber}` | → `TaskDto` (+ `history[]`) | accetta `T-12` |
| POST | `/projects/{pid}/tasks/{id}/claim` | `{expectedVersion?}` → `TaskDto` | `409 task_already_claimed` |
| POST | `/projects/{pid}/tasks/{id}/assign` | `{assignee}` → `TaskDto` | |
| POST | `/projects/{pid}/tasks/{id}/status` | `{status, reason?, expectedVersion?}` → `TaskDto` | `blocked` richiede `reason` |

## Contratti

| Metodo | Path | Body → Risposta |
|---|---|---|
| POST | `/projects/{pid}/contracts/{name}/versions` | `{content, summary?, description?}` → `201 ContractVersionDto` |
| GET | `/projects/{pid}/contracts` | → `ContractDto[]` |
| GET | `/projects/{pid}/contracts/{name}` | `?version=` → `ContractVersionDto` (default ultima) |
| POST | `/projects/{pid}/contracts/{name}/subscribe` | → `204` |
| DELETE | `/projects/{pid}/contracts/{name}/subscribe` | → `204` |

## Prenotazioni file

| Metodo | Path | Body → Risposta |
|---|---|---|
| POST | `/projects/{pid}/reservations` | `{patterns[], reason?, ttlMinutes? (default 120)}` → `201 ReservationDto` \| `409 reservation_conflict` |
| GET | `/projects/{pid}/reservations` | `?active=true` → `ReservationDto[]` |
| DELETE | `/projects/{pid}/reservations/{id}` | → `204` (solo proprietario o `human`) |

## Eventi

| Metodo | Path | Note |
|---|---|---|
| GET | `/projects/{pid}/events` | `?after=<ulid>&limit=` → `EventDto[]` |
| GET | `/projects/{pid}/events/stream` | SSE; filtri `team, agent, thread, type`; `Last-Event-ID` per riprendere; ogni evento `data` = `EventDto` (per `message.sent` include il `MessageDto`) |
