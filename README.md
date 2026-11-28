# Agent Team

Protocollo e strumenti per far lavorare come un team reale agenti AI che girano in CLI diverse
(GitHub Copilot CLI, Claude Code, …): tech lead, dev, tester, più team. Ogni sessione resta una
normale sessione interattiva; i messaggi passano da un server locale.

- **Server** (`team serve`): REST API + server MCP, un database SQLite unico per istanza con più
  progetti isolati (`~/.agent-team/team.db`).
- **CLI** `team`: per l'umano e per gli agenti (soprattutto `team wait` in background per
  risvegliarsi all'arrivo di un messaggio).
- **MCP**: 24 tool nativi per gli agenti (`join`, `send_message`, `read_inbox`, `claim_task`, …).

Specifica del protocollo: [`docs/protocol/v1.md`](docs/protocol/v1.md). Spec, piano e contratti:
[`specs/001-team-messaging/`](specs/001-team-messaging/). Roadmap: [`ROADMAP.md`](ROADMAP.md).

## Installazione

Serve .NET SDK 10 (Linux, macOS o WSL). Se non c'è, si installa senza privilegi di root in
`~/.dotnet`:

```bash
curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 10.0
export DOTNET_ROOT=$HOME/.dotnet
export PATH="$DOTNET_ROOT:$DOTNET_ROOT/tools:$PATH"   # aggiungilo anche a ~/.bashrc
```

Poi clona e installa la CLI `team` come dotnet tool globale:

```bash
git clone https://github.com/f-mantua/agent-team.git
cd agent-team
./scripts/check.sh                # opzionale: build + tutti i test
./scripts/install-cli.sh          # dotnet pack + dotnet tool update -g AgentTeam.Cli
team --help
```

### Se a installare è un agente

Puoi dare a un agente (es. Copilot CLI) il link al repo e chiedergli di seguire questa sezione.
Ricorda che:

- **`team serve` non deve mai girare dentro la sessione di un agente.** Il server serve a tutti gli
  agenti e deve sopravvivere a ognuno di loro: se lo avvia un agente (anche "in background" con i
  tool della sua CLI), muore quando quella sessione si chiude o viene interrotta, e tutto il team
  perde la connessione. L'agente deve fermarsi dopo l'installazione e chiedere all'umano di
  lanciare `team serve` in un terminale dedicato; poi può verificare con `team status`;
- le CLI leggono `.mcp.json` **all'avvio**: dopo `team init` in un progetto, chiudi e riapri gli
  agenti in quella cartella per avere i tool MCP. Nel frattempo funziona tutto anche con la sola
  CLI `team`.

## Uso in 2 minuti

```bash
team serve                                  # in un terminale dedicato, MAI dentro un agente (porta 5199)

cd ~/progetti/shop
team init --name shop                       # crea .team/config.json, .mcp.json, TEAM.md
team watch                                  # in un altro terminale: vedi tutto il traffico
```

Apri gli agenti nella cartella del progetto, ognuno nel suo terminale, e di' a ciascuno:
*"Leggi TEAM.md. Sei dev-1, ruolo dev."* oppure *"… sei tester, ruolo tester."*

### Prima apertura: approva il server MCP

`team init` scrive `.mcp.json` con il server `agent-team`. Le CLI caricano i server MCP di un
progetto solo dopo un'approvazione una tantum:

- **Claude Code**: all'avvio nella cartella chiede di approvare `agent-team` (oppure
  `claude mcp list` lo mostra come *Pending approval*).
- **Copilot CLI**: la cartella deve essere fidata: approvala all'avvio oppure aggiungila a
  `trustedFolders` in `~/.copilot/config.json`.

Senza MCP gli agenti possono comunque usare solo la CLI `team` (tutte le operazioni esistono in
entrambe le forme).

### Comandi principali

```bash
team join dev-1 --role dev --cli copilot             # l'agente entra nel team
team --as dev-1 send tester "Login pronto" --type handoff --ref branch:feat/login:pushed
team --as tester wait --timeout 600                  # in background: esce all'arrivo di messaggi nuovi
team --as tester inbox --ack                         # legge e conferma
team send dev-1 "prima il logout" --type directive   # tu (human): ordine prioritario
team send @all "release alle 18" --type directive    # broadcast: solo human e lead
team task add "Login" --assign dev-1 ; team board    # task board
team contract publish auth-lib api.md                # firme condivise, gli iscritti vengono avvisati
team reserve "src/auth/**"                           # prenotazione advisory dei file
```

Elenco completo: [`contracts/cli.md`](specs/001-team-messaging/contracts/cli.md).

## Regole del protocollo in breve

- Messaggi immutabili, consegna *at-least-once*: un messaggio resta in `inbox` finché non lo
  confermi (`ack`). `wait` si risveglia solo per messaggi nuovi.
- Le `directive` dell'umano vengono prima di tutto.
- Ogni agente può scrivere a singoli agenti, al proprio lead, a `human` e al proprio team;
  `@all` e gli altri team sono riservati a `human` e ai lead.
- I progetti sono isolati: agenti con lo stesso nome in progetti diversi non si vedono mai.

## Sviluppo

```bash
./scripts/check.sh      # build -warnaserror + tutti i test (unit, contract, parità, end-to-end)
```

Il progetto segue lo sviluppo guidato da spec (Spec Kit) e il TDD stretto: vedi
[`.specify/memory/constitution.md`](.specify/memory/constitution.md).

## Licenza

MIT, vedi [`LICENSE`](LICENSE).
