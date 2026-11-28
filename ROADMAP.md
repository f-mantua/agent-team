# Agent Team — Roadmap

## v1 — Locale (in corso: `specs/001-team-messaging`)
- Un server per macchina, un database unico per istanza, più progetti isolati.
- Messaggi, attesa/risveglio, task board `local`, contratti, prenotazione file, più team.
- Superfici: REST API locale, MCP server, CLI `team`.
- CLI agenti supportate: GitHub Copilot CLI, Claude Code.

## v2 — Board GitHub
- Provider di board `github` (GitHub Projects v2 + Issues) configurato in `team init`.
- Presa in carico dei task tramite assegnazione issue, con risoluzione dei conflitti.
- Coordinamento tra persone diverse tramite board condivisa + git.
- Possibile ponte: commenti GitHub → messaggi locali.

## v3 — Più macchine
- Agenti su macchine diverse che comunicano tra loro (server condiviso in rete/cloud o federazione
  tra server).
- Utenti, autenticazione, proprietari degli agenti e permessi (`directive` solo dal proprietario
  o dal lead).
- Storage su motore server (es. Postgres con row-level security).

## Porte aperte già in v1 (per non bloccare v2/v3)
- URL del server configurabile per progetto.
- Token di sessione già nel protocollo.
- Storage e board dietro interfacce del Core; ogni operazione richiede il progetto.
- Riferimenti git condivisibili (branch, commit, PR, `pushed`) nei messaggi.
- Identificativi univoci generati (ULID) per progetti e messaggi, nessuna dipendenza dai nomi.
