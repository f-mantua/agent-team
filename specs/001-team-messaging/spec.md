# Feature Specification: Team Messaging v1 — protocollo e strumenti di collaborazione tra agenti

**Feature Branch**: `001-team-messaging`

**Created**: 2026-11-28

**Status**: Draft

**Input**: User description: "Protocollo di comunicazione tra agenti e framework multi-agente tra CLI
diverse (GitHub Copilot CLI, Claude Code, ecc.). Sessioni separate si scambiano messaggi come un team
reale: (1) un tech lead coordina agenti secondari in altre CLI e l'umano può intervenire su
chiunque; (2) dev e tester si passano il lavoro e i bug; (3) più dev in catena (libreria → API →
frontend) si comunicano le firme; (4) più team che comunicano tra loro. Oggi l'esperimento usa un
file condiviso con task in background e polling in Copilot: va standardizzato. Il sistema offre una
CLI/API e un server di strumenti per agenti (MCP), storage locale leggero in un file, con possibili
integrazioni future (es. board GitHub). Un unico server per macchina serve più progetti, ciascuno
con la propria board come parametro di inizializzazione, in un unico database per istanza, con
isolamento completo tra progetti."

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Passaggio di lavoro dev ↔ tester (Priority: P1)

Due sessioni di agenti, in due terminali distinti, si uniscono allo stesso team con i ruoli `dev`
e `tester`. Il dev finisce un lavoro e invia al tester un messaggio di consegna (handoff) con i
riferimenti (branch, file). Il tester, che era in attesa, viene risvegliato dall'arrivo del
messaggio, testa, e risponde con un messaggio di tipo bug nello stesso thread. Il dev, a sua volta
in attesa, riceve il bug, lo corregge e riconsegna. Il ciclo continua finché il tester conferma.

**Why this priority**: È il ciclo minimo che sostituisce l'esperimento attuale (file condiviso +
polling) e dimostra il valore del protocollo: identità, invio, ricezione, attesa, conferma.

**Independent Test**: Avviare due sessioni, registrarle, eseguire tre giri handoff → bug → handoff
→ conferma usando solo i comandi da terminale, e verificare che ogni messaggio arrivi una volta,
nell'ordine, nello stesso thread, senza intervento umano.

**Acceptance Scenarios**:

1. **Given** un team vuoto, **When** un agente si registra come `dev-1` con ruolo `dev`,
   **Then** compare nell'elenco dei membri del team con ruolo, tipo di CLI e stato.
2. **Given** `tester` in attesa di messaggi, **When** `dev-1` gli invia un handoff,
   **Then** l'attesa del tester termina entro 2 secondi restituendo il messaggio completo
   (mittente, tipo, thread, testo, riferimenti).
3. **Given** un messaggio ricevuto, **When** il destinatario lo conferma (ack), **Then** il
   messaggio non compare più tra i non letti e il mittente può vedere che è stato confermato.
4. **Given** un messaggio non confermato, **When** il destinatario rilegge la propria inbox,
   **Then** il messaggio è ancora presente (nessun messaggio si perde).
5. **Given** un thread `login` con più messaggi, **When** un agente chiede la storia del thread,
   **Then** riceve tutti i messaggi in ordine cronologico.

---

### User Story 2 - L'umano interviene su qualunque agente (Priority: P1)

L'utente umano, da un proprio terminale, vede in tempo reale tutto il traffico del team, scrive a
un singolo agente o a tutto il team, invia direttive prioritarie e fa domande attendendo la
risposta. In qualsiasi momento può anche entrare direttamente nella sessione di un agente (in
attesa o al lavoro) e parlarci, senza rompere la collaborazione del team.

**Why this priority**: Il controllo umano è un principio della constitution; senza di esso il team
di agenti non è governabile.

**Independent Test**: Con due agenti attivi, l'umano invia una direttiva a `dev-1` e una domanda a
`tester`; verificare che la direttiva venga presentata come prioritaria, che la risposta alla
domanda arrivi all'umano, e che la vista in tempo reale mostri tutti i messaggi scambiati.

**Acceptance Scenarios**:

1. **Given** un team attivo, **When** l'umano apre la vista del traffico, **Then** vede ogni nuovo
   messaggio del team entro 2 secondi dall'invio.
2. **Given** `dev-1` ha messaggi normali non letti, **When** l'umano gli invia una `directive`,
   **Then** alla successiva lettura dell'inbox la direttiva viene presentata per prima.
3. **Given** l'umano invia una domanda a `tester` chiedendo di attendere la risposta, **When** il
   tester risponde nel thread, **Then** l'umano riceve la risposta senza dover controllare a mano.
4. **Given** un agente sta aspettando messaggi in background, **When** l'umano scrive direttamente
   nella sessione di quell'agente, **Then** l'agente risponde all'umano e l'attesa dei messaggi
   del team non va persa (può essere ripresa senza perdere messaggi).

---

### User Story 3 - Gli agenti usano gli strumenti nativi della propria CLI (Priority: P1)

Ogni agente può eseguire tutte le operazioni del protocollo sia tramite comandi da terminale sia
tramite strumenti nativi esposti dal server secondo lo standard di tool per agenti (MCP), senza
dover conoscere la sintassi dei comandi. Le due vie producono esattamente lo stesso risultato.

**Why this priority**: È ciò che rende il sistema indipendente dalla CLI (Copilot, Claude Code,
altre) e riduce gli errori di formato degli agenti.

**Independent Test**: Collegare una sessione Copilot e una sessione Claude Code al server come
strumenti; far inviare un messaggio dall'una all'altra tramite strumenti e verificare che lo stesso
messaggio sia visibile e identico anche via comando da terminale.

**Acceptance Scenarios**:

1. **Given** un agente collegato agli strumenti del server, **When** elenca gli strumenti
   disponibili, **Then** trova almeno registrazione, invio, lettura inbox, ack, attesa, task e
   contratti, ciascuno con descrizione dei parametri.
2. **Given** un invio fatto via strumento, **When** il destinatario legge via comando da
   terminale, **Then** vede lo stesso messaggio con gli stessi campi.
3. **Given** un parametro non valido (es. tipo di messaggio inesistente), **When** l'agente invoca
   lo strumento, **Then** riceve un errore esplicito che spiega cosa correggere e nulla viene salvato.

---

### User Story 4 - Il tech lead coordina il team con una task board (Priority: P2)

Un agente con ruolo `lead` scompone il lavoro in task sulla board condivisa e li assegna ai membri
(o li lascia liberi da prendere). Gli agenti prendono un task, ne aggiornano lo stato e segnalano
blocchi; il lead e l'umano vedono l'avanzamento complessivo.

**Why this priority**: Abilita lo scenario "tech lead + agenti secondari" e dà struttura al lavoro
oltre ai semplici messaggi.

**Independent Test**: Il lead crea tre task, ne assegna uno a `dev-1`, due agenti provano a
prendere contemporaneamente lo stesso task libero; verificare che uno solo lo ottenga e che la
board mostri stati e assegnatari corretti.

**Acceptance Scenarios**:

1. **Given** il lead crea un task assegnato a `dev-1`, **When** il task viene creato, **Then**
   `dev-1` riceve automaticamente un messaggio di tipo `task` che lo riferisce.
2. **Given** un task libero, **When** due agenti lo prendono contemporaneamente, **Then**
   esattamente uno ne diventa assegnatario e l'altro riceve un rifiuto esplicito.
3. **Given** un task in corso, **When** l'assegnatario lo porta a `blocked` con una motivazione,
   **Then** il lead riceve una notifica con la motivazione.
4. **Given** la board, **When** l'umano o il lead la consultano, **Then** vedono tutti i task con
   stato (`todo`, `doing`, `review`, `done`, `blocked`), assegnatario e ultimo aggiornamento.

---

### User Story 5 - Contratti condivisi tra dev in catena (Priority: P2)

Il dev della libreria pubblica il contratto (firme, interfacce) della propria componente. Il dev
dell'API e il dev del frontend si iscrivono a quel contratto: leggono sempre la versione corrente
e vengono avvisati quando cambia, con indicazione di cosa è cambiato.

**Why this priority**: Abilita lo scenario "libreria → API → frontend" senza che gli agenti
debbano chiedersi continuamente le firme.

**Independent Test**: Pubblicare il contratto `auth-lib` v1, iscrivere due agenti, pubblicare la v2;
verificare che entrambi ricevano una notifica con il riferimento alla nuova versione e che la v1
resti consultabile.

**Acceptance Scenarios**:

1. **Given** un agente pubblica il contratto `auth-lib`, **When** un altro agente lo richiede,
   **Then** ottiene il contenuto dell'ultima versione, l'autore e la data.
2. **Given** due agenti iscritti a `auth-lib`, **When** l'autore ne pubblica una nuova versione,
   **Then** entrambi ricevono un messaggio di tipo `contract` con versione vecchia e nuova.
3. **Given** più versioni di un contratto, **When** un agente chiede una versione precedente,
   **Then** la ottiene invariata.

---

### User Story 6 - Prenotazione dei file per evitare conflitti (Priority: P3)

Un agente dichiara di stare modificando un insieme di file (prenotazione advisory). Gli altri
agenti che provano a prenotare file sovrapposti vengono avvisati di chi li sta già usando.

**Why this priority**: Riduce i conflitti quando più agenti lavorano sullo stesso repository, ma
il lavoro su branch separati già mitiga il problema.

**Independent Test**: `dev-1` prenota `src/auth/**`; `dev-2` prova a prenotare `src/auth/login.ts`
e riceve un avviso con il nome di `dev-1`; dopo il rilascio la prenotazione di `dev-2` riesce.

**Acceptance Scenarios**:

1. **Given** una prenotazione attiva di `dev-1`, **When** `dev-2` prenota file sovrapposti,
   **Then** riceve un conflitto che indica proprietario e scadenza della prenotazione.
2. **Given** una prenotazione scaduta o rilasciata, **When** un altro agente prenota gli stessi
   file, **Then** la prenotazione riesce.

---

### User Story 7 - Più team che comunicano (Priority: P3)

Sulla stessa macchina esistono più team (es. `backend` e `frontend`). Ogni agente è indirizzabile
come `nome@team`; si può scrivere a un intero team (broadcast) o al suo lead. I messaggi tra team
diversi sono possibili solo con indirizzo esplicito del team destinatario.

**Why this priority**: Abilita lo scenario "team di team"; il routing avanzato (gerarchie, gateway
automatici) è rimandato a versioni successive.

**Independent Test**: Creare due team con un lead ciascuno; il lead di `backend` scrive a
`lead@frontend` e a `@frontend`; verificare che il primo messaggio arrivi solo al lead e il secondo
a tutti i membri di `frontend`, e nessuno a membri di altri team.

**Acceptance Scenarios**:

1. **Given** due team, **When** il lead di `backend` scrive a `@frontend`, **Then** ogni membro
   di `frontend` riceve il messaggio, e nessun membro di altri team lo riceve.
3. **Given** un agente con ruolo `dev` del team `backend`, **When** prova a scrivere a `@all` o
   a `@frontend`, **Then** l'invio viene rifiutato con un errore che indica di scrivere al lead o
   all'umano; **When** scrive a `@backend`, **Then** lo ricevono tutti gli altri membri di `backend`.
4. **Given** l'umano scrive a `@all`, **When** il messaggio viene inviato, **Then** lo ricevono
   tutti gli agenti di tutti i team del progetto, e nessun agente di altri progetti.
2. **Given** un agente indirizza solo `tester` senza team, **When** il mittente appartiene a
   `backend`, **Then** il messaggio è indirizzato a `tester@backend`.

---

### User Story 8 - Più progetti sullo stesso server, board come parametro (Priority: P2)

Sulla stessa macchina l'umano lavora a più progetti (es. `shop-backend` con 2 agenti e
`app-mobile` con 3 agenti), tutti serviti dalla stessa istanza del server. All'inizializzazione di
ogni progetto si indica dove si trova la sua board dei task (locale, o in futuro una board GitHub);
gli agenti di quel progetto trovano i task lì senza doverlo sapere. I progetti sono completamente
isolati: messaggi, task, contratti e membri di un progetto non sono mai visibili dall'altro.

**Why this priority**: È l'uso reale quotidiano (più repository in parallelo) e la base per
collegare in futuro ogni progetto alla propria board esterna.

**Independent Test**: Inizializzare due progetti con lo stesso nome di team e agenti omonimi
(`dev-1` in entrambi); scambiare messaggi in ciascuno e verificare che nessun messaggio, task o
contratto attraversi i progetti e che ogni progetto riporti la propria configurazione di board.

**Acceptance Scenarios**:

1. **Given** una cartella di progetto senza configurazione, **When** l'umano esegue
   l'inizializzazione indicando nome e board, **Then** il progetto riceve un identificativo
   univoco generato, viene registrato sul server e la configurazione viene salvata nella cartella.
2. **Given** un progetto già registrato con nome `shop`, **When** si inizializza un altro progetto
   con lo stesso nome, **Then** l'operazione segnala il conflitto e propone un nome alternativo;
   i due progetti restano distinti dal loro identificativo.
3. **Given** due progetti attivi con agenti omonimi, **When** `dev-1` del primo invia a `tester`,
   **Then** il messaggio arriva solo a `tester` del primo progetto.
4. **Given** un agente avviato dentro la cartella di un progetto (o una sua sottocartella),
   **When** usa comandi o strumenti senza indicare il progetto, **Then** opera automaticamente sul
   progetto di quella cartella.
5. **Given** un progetto configurato con board `local`, **When** un agente chiede i propri task,
   **Then** li ottiene dalla board del progetto; cambiando il provider di board in configurazione
   gli strumenti e i comandi usati dall'agente restano gli stessi.

---

### Edge Cases

- **Destinatario inesistente**: l'invio a un agente o team non registrato fallisce con errore
  esplicito; nessun messaggio viene salvato.
- **Destinatario offline**: il messaggio viene comunque accodato e consegnato alla sua prossima
  lettura o attesa; il mittente vede lo stato "non ancora letto".
- **Invio duplicato** (stesso messaggio reinviato dopo un errore di rete): con la stessa chiave di
  idempotenza il messaggio viene salvato una sola volta.
- **Attesa senza messaggi**: l'attesa termina allo scadere del timeout indicato con un esito
  "nessun messaggio" distinguibile da un errore.
- **Server non in esecuzione**: comandi e strumenti restituiscono un errore chiaro con
  l'indicazione di come avviarlo, senza bloccarsi indefinitamente.
- **Riavvio del server**: nessun messaggio, task o contratto viene perso; le attese in corso
  terminano con errore recuperabile e possono essere rilanciate.
- **Nome già in uso**: la registrazione con un nome già attivo nel team fallisce, a meno che si
  tratti della stessa sessione che si ri-registra (ripresa dopo crash), che recupera la propria inbox.
- **Messaggio troppo grande**: testi oltre 64 KB vengono rifiutati invitando a usare riferimenti
  a file.
- **Agente inattivo**: un agente che non dà segni di vita oltre la soglia configurata viene
  mostrato come `offline` senza rimuoverlo né perderne i messaggi.

## Requirements *(mandatory)*

### Functional Requirements

**Identità e team**

- **FR-001**: Il sistema MUST permettere a una sessione di registrarsi in un team con nome, ruolo
  (`lead`, `dev`, `tester`, `reviewer`, `human` o personalizzato) e tipo di CLI.
- **FR-002**: Il sistema MUST mantenere per ogni agente uno stato (`idle`, `busy`, `waiting`,
  `offline`) e l'istante dell'ultima attività.
- **FR-003**: Il sistema MUST permettere di elencare team e membri con ruolo e stato.
- **FR-004**: L'umano MUST essere rappresentato come membro speciale `human` presente in ogni team.

**Messaggi**

- **FR-005**: Ogni messaggio MUST contenere: identificativo univoco ordinabile, versione del
  protocollo, mittente, uno o più destinatari, tipo, thread, eventuale messaggio a cui risponde,
  priorità, testo, riferimenti (file, commit, URL, task, contratti), istante di invio.
- **FR-006**: I tipi di messaggio MUST includere almeno: `task`, `status`, `handoff`, `bug`,
  `question`, `answer`, `contract`, `directive`, `ack`, `info`.
- **FR-007**: I destinatari MUST poter essere un agente (`nome` o `nome@team`), un team intero
  (`@team`), il lead di un team (`lead@team`), l'umano (`human`) o tutti gli agenti del progetto
  (`@all`, escluso il mittente; mai agenti di altri progetti).
- **FR-007a**: `@all` e il broadcast a un team diverso dal proprio MUST essere usabili solo
  dall'umano e dagli agenti con ruolo `lead`. Tutti gli agenti possono scrivere al proprio team
  (`@<mio-team>`). Negli altri casi l'invio MUST fallire con errore esplicito; per comunicare
  fuori dal proprio team un agente scrive al proprio lead, all'umano o a singoli agenti.
  `all`, `human` e `lead` sono nomi riservati e non possono essere usati per team o agenti.
- **FR-008**: I messaggi MUST essere immutabili dopo l'invio; lo stato di lettura/conferma è
  tracciato separatamente per ciascun destinatario.
- **FR-009**: Il sistema MUST garantire che ogni messaggio venga consegnato almeno una volta a
  ogni destinatario e resti visibile come non letto finché non viene confermato.
- **FR-010**: L'invio MUST accettare una chiave di idempotenza opzionale che impedisce duplicati.
- **FR-011**: La lettura dell'inbox MUST restituire prima le `directive`, poi gli altri messaggi per
  priorità e ordine di arrivo.
- **FR-012**: Il sistema MUST permettere di consultare la storia completa di un thread.
- **FR-013**: Un agente MUST poter inviare una `question` e attendere la relativa `answer` con un
  timeout.

**Attesa e risveglio**

- **FR-014**: Un agente MUST poter attendere nuovi messaggi con un'operazione che termina appena
  arriva almeno un messaggio non letto, oppure allo scadere di un timeout configurabile.
- **FR-015**: L'attesa MUST essere eseguibile come processo in background da qualunque CLI in
  grado di lanciare comandi da terminale, senza richiedere integrazioni specifiche della CLI.
- **FR-016**: L'interruzione di un'attesa MUST NOT causare la perdita o la conferma implicita di
  messaggi.

**Task board**

- **FR-017**: Il sistema MUST permettere di creare task con titolo, descrizione, assegnatario
  opzionale, dipendenze opzionali da altri task e riferimenti.
- **FR-018**: Gli stati di un task MUST essere `todo`, `doing`, `review`, `done`, `blocked`, con
  storico dei cambi di stato (chi, quando, motivazione).
- **FR-019**: La presa in carico di un task libero MUST essere atomica: con richieste concorrenti
  un solo agente la ottiene.
- **FR-020**: Assegnazioni e passaggi a `blocked` o `review` MUST generare automaticamente
  messaggi verso l'assegnatario o il lead del team.

**Contratti**

- **FR-021**: Un agente MUST poter pubblicare un contratto con nome, contenuto testuale e
  descrizione; ogni pubblicazione crea una nuova versione numerata, le precedenti restano leggibili.
- **FR-022**: Gli agenti MUST potersi iscrivere a un contratto e ricevere un messaggio `contract`
  a ogni nuova versione.

**Prenotazione file**

- **FR-023**: Un agente MUST poter prenotare in modo advisory un insieme di percorsi/pattern con
  scadenza, rilasciarli, e ricevere un conflitto esplicito su sovrapposizioni con prenotazioni
  attive di altri.

**Superfici di accesso**

- **FR-024**: Tutte le operazioni MUST essere disponibili tramite comandi da terminale, tramite
  interfaccia di programmazione HTTP locale e tramite strumenti nativi per agenti (MCP), con lo
  stesso comportamento e gli stessi errori.
- **FR-025**: I comandi da terminale MUST offrire output leggibile per l'umano e output strutturato
  (JSON) per agenti e script.
- **FR-026**: L'umano MUST disporre di una vista in tempo reale di tutto il traffico, filtrabile per
  team, agente, thread e tipo.

**Istruzioni per gli agenti**

- **FR-027**: Il progetto MUST fornire un file di istruzioni standard che un agente legge per
  unirsi a un team: chi è, chi sono i membri, come comunicare, quando attendere, priorità delle
  direttive, comportamento quando l'umano gli parla direttamente.
- **FR-028**: Il sistema MUST fornire un comando che genera la configurazione necessaria per
  collegare una CLI supportata (almeno Copilot CLI e Claude Code) agli strumenti del server.

**Durabilità, osservabilità, estendibilità**

- **FR-029**: Tutti i dati di tutti i progetti (progetti, team, agenti, messaggi, stati di lettura,
  task, contratti, prenotazioni, eventi) MUST persistere in un unico archivio per istanza del
  server, creato automaticamente al primo avvio e aggiornato automaticamente tra versioni, e MUST
  sopravvivere al riavvio del server.
- **FR-030**: Ogni evento rilevante MUST essere registrato in un log consultabile in ordine
  cronologico.
- **FR-031**: Task e messaggi MUST poter essere sincronizzati in futuro con sistemi esterni (es.
  board GitHub) tramite un punto di estensione, senza modificare il protocollo; nessuna
  integrazione esterna è inclusa in questa versione.

**Progetti e board**

- **FR-032**: Il sistema MUST permettere di inizializzare un progetto in una cartella indicando un
  nome leggibile e la board dei task; l'inizializzazione genera un identificativo di progetto
  univoco e immutabile e salva la configurazione (identificativo, nome, indirizzo del server,
  board) in un file nella cartella, condivisibile in versionamento e privo di segreti.
- **FR-033**: Il nome leggibile di un progetto MUST essere unico per istanza del server; un
  conflitto di nome MUST essere segnalato con una proposta alternativa. L'identità del progetto è
  sempre l'identificativo, mai il nome.
- **FR-034**: Ogni dato (team, agente, messaggio, task, contratto, prenotazione, evento) MUST
  appartenere a esattamente un progetto e MUST NOT essere leggibile o modificabile nel contesto di
  un altro progetto; nomi di team e agenti sono unici solo all'interno del progetto.
- **FR-035**: Comandi da terminale e strumenti per agenti MUST determinare il progetto in uso
  automaticamente dalla cartella di lavoro (risalendo le cartelle fino alla configurazione) o da
  un parametro esplicito; senza progetto determinabile MUST fallire con un errore esplicito.
- **FR-036**: L'inizializzazione MUST generare per il progetto la configurazione per collegare le
  CLI supportate agli strumenti del server già vincolata a quel progetto, e il file di istruzioni
  per gli agenti con le informazioni sul progetto e sulla sua board.
- **FR-037**: La board dei task MUST essere un parametro del progetto con un provider (`local` in
  questa versione; `github` previsto) e le sue impostazioni; le operazioni sui task di agenti e
  umano MUST essere identiche indipendentemente dal provider.
- **FR-038**: Ogni task MUST poter riportare un identificativo e un link esterni (es. issue di una
  board GitHub) per il collegamento con la board del provider.
- **FR-039**: La registrazione di un agente MUST restituire un token di sessione legato a
  progetto, team e agente, da usare nelle operazioni successive; un'operazione con un token di un
  altro progetto MUST essere rifiutata.
- **FR-040**: I riferimenti nei messaggi MUST poter indicare oggetti git condivisibili (branch,
  commit, pull request, con indicazione se già pubblicati sul remoto) oltre ai percorsi locali.

### Key Entities

- **Project**: contenitore isolato di tutto il resto; identificativo univoco generato, nome
  leggibile unico sul server, cartella di origine, configurazione della board (provider e
  impostazioni).
- **Team**: gruppo di agenti con un nome univoco nel progetto; ha un lead opzionale.
- **Agent**: membro di un team; nome, ruolo, tipo di CLI, stato, ultima attività, token di
  sessione. Indirizzo `nome@team`, univoco nel progetto.
- **Message**: busta immutabile del protocollo (vedi FR-005); appartiene a un thread.
- **Thread**: conversazione identificata da un nome/ID che raggruppa messaggi correlati.
- **Receipt**: stato di consegna di un messaggio per un singolo destinatario (consegnato, letto,
  confermato, con istanti).
- **Task**: unità di lavoro sulla board del progetto; stato, assegnatario, dipendenze, storico,
  identificativo/link esterno opzionale.
- **Contract**: interfaccia pubblicata da un agente, con versioni e iscritti.
- **FileReservation**: prenotazione advisory di percorsi con proprietario e scadenza.
- **Event**: voce del log di audit (tipo, attore, istante, riferimento all'oggetto).

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: Un agente in attesa riceve un nuovo messaggio entro 2 secondi dall'invio nel 95% dei
  casi su una singola macchina.
- **SC-002**: Lo scenario dev ↔ tester completa 5 giri consecutivi handoff → bug → handoff senza
  intervento umano e con zero messaggi persi o duplicati.
- **SC-003**: Dopo un riavvio del server durante uno scenario attivo, il 100% dei messaggi, task e
  contratti è ancora presente e lo scenario riprende senza perdite.
- **SC-004**: Una nuova sessione di agente si unisce a un team esistente e invia il primo messaggio
  in meno di 2 minuti seguendo solo il file di istruzioni.
- **SC-005**: Almeno due CLI di agenti diverse (Copilot CLI e Claude Code) collaborano nello stesso
  team completando lo scenario dev ↔ tester.
- **SC-006**: Per ogni operazione, il risultato ottenuto da comando, interfaccia HTTP e strumento
  per agenti è identico (verificato da test automatici sul 100% delle operazioni).
- **SC-007**: Il sistema gestisce 20 agenti contemporanei su una macchina con le stesse
  prestazioni di SC-001.
- **SC-008**: L'umano vede qualunque messaggio del team nella vista in tempo reale entro 2 secondi.
- **SC-009**: Con due progetti attivi sullo stesso server, con team e agenti omonimi, zero
  messaggi, task o contratti risultano visibili nel progetto sbagliato (verificato da test
  automatici).
- **SC-010**: Inizializzare un nuovo progetto e averlo pronto per il primo agente richiede un solo
  comando e meno di 1 minuto.

## Assumptions

- Tutte le sessioni girano sulla stessa macchina (incluso WSL); comunicazione multi-macchina fuori
  scope per la v1. L'indirizzo del server è comunque configurabile per progetto, così da poter
  spostare in futuro l'istanza su un server condiviso o in cloud senza cambiare il protocollo.
- Roadmap: **v1** (questa spec) solo locale, board `local`; **v2** board GitHub come provider;
  **v3** agenti su macchine diverse che comunicano tra loro (server condiviso o federato). La v1
  MUST NOT precludere v2 e v3: indirizzo del server configurabile, token di sessione nel
  protocollo, storage dietro interfacce, riferimenti git condivisibili, provider di board
  sostituibile.
- Coordinamento tra persone diverse in v1/v2: ogni persona ha i propri agenti e il proprio server
  locale; chi lavora a quale task si coordina sulla board condivisa e sul repository git. La
  messaggistica tra agenti di macchine diverse è prevista in v3.
- Nessuna autenticazione utente nella v1: il server accetta connessioni solo locali; il token di
  sessione (FR-039) serve a identificare agente e progetto, non a proteggere da utenti malevoli.
- Un'istanza del server = un archivio dati unico che contiene tutti i progetti; più istanze sulla
  stessa macchina sono possibili su porte e cartelle dati diverse.
- Le sessioni degli agenti restano interattive in terminali normali: l'umano può sempre entrarci
  direttamente; il sistema non gestisce l'avvio o la chiusura delle CLI degli agenti.
- Il risveglio si basa sull'attesa in background (comando che termina all'arrivo di un messaggio);
  hook specifici delle singole CLI sono ottimizzazioni future.
- Lo standard di strumenti per agenti adottato è MCP, supportato da Copilot CLI e Claude Code.
- Contratti e messaggi contengono testo; file binari e artefatti grandi si condividono tramite
  riferimenti a percorsi nel repository.
- Retention: i dati si conservano indefinitamente nel file locale; pulizia/archiviazione fuori scope.
- Integrazioni con GitHub (Projects, Issues) e altri sistemi sono fuori scope, ma previste dal
  punto di estensione (FR-031).
- Il formato dell'esperimento file-based esistente dell'utente può essere importato o ignorato;
  non è richiesta compatibilità retroattiva.
