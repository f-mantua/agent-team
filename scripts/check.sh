#!/usr/bin/env bash
# Gate di qualità: build senza warning + tutti i test. Da eseguire prima di ogni merge.
set -euo pipefail
cd "$(dirname "$0")/.."
dotnet build AgentTeam.slnx -warnaserror -nologo -v q
dotnet test --solution AgentTeam.slnx --no-build
