#!/usr/bin/env bash
# Packs the `team` CLI as a dotnet tool and installs (or updates) it globally from the local feed.
# Usage: ./scripts/install-cli.sh [nupkg-folder]   (default: ./bin/nupkg, outside version control)
set -euo pipefail
cd "$(dirname "$0")/.."
out="${1:-./bin/nupkg}"
mkdir -p "$out"
dotnet pack src/AgentTeam.Cli -c Release -o "$out" -nologo
dotnet tool update -g AgentTeam.Cli --add-source "$out"
echo "Installed: $(command -v team || echo 'team (add ~/.dotnet/tools to PATH)')"
