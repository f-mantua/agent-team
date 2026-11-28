#!/usr/bin/env bash
# Impacchetta la CLI `team` come dotnet tool e la installa (o aggiorna) globalmente dal feed locale.
# Uso: ./scripts/install-cli.sh [cartella-nupkg]   (default: ./bin/nupkg, fuori dal controllo di versione)
set -euo pipefail
cd "$(dirname "$0")/.."
out="${1:-./bin/nupkg}"
mkdir -p "$out"
dotnet pack src/AgentTeam.Cli -c Release -o "$out" -nologo
dotnet tool update -g AgentTeam.Cli --add-source "$out"
echo "Installato: $(command -v team || echo 'team (aggiungi ~/.dotnet/tools al PATH)')"
