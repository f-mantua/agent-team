# Quickstart / validation: Docker Image and CLI Binaries (003)

## Automated

```bash
./scripts/check.sh                 # unit/CLI tests + install.sh tests
./scripts/check.sh --dist          # also publishes the executable for this platform and runs it
./scripts/check.sh --docker        # also builds the image and runs it (Docker required)
```

## Manual

1. `./scripts/publish-binaries.sh 0.2.0-dev linux-x64` → `dist/team-linux-x64`, `dist/SHA256SUMS`.
2. In a container without .NET: `docker run --rm -v "$PWD/dist:/d" debian:stable-slim /d/team-linux-x64 --version` → `0.2.0-dev`.
3. `AGENT_TEAM_RELEASE_URL=file://$PWD/<fake release> AGENT_TEAM_INSTALL_DIR=/tmp/t sh install.sh` → installed, PATH hint.
4. `docker compose up -d --build` → `docker compose ps` shows healthy within 10 s;
   `team health` on the host → ok.
5. `team init --name demo && team join dev-1 --role dev` in an empty git folder; `team board --web`.
6. `docker compose down && docker compose up -d` → `team --as dev-1 inbox` still works; project
   still listed.
7. From another device on the network: `http://<pc-ip>:5199/health` → refused.
8. `docker compose exec server team health` → ok; `docker compose exec server id -u` → not 0.
