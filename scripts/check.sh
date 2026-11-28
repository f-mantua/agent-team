#!/usr/bin/env bash
# Gate di qualità: build senza warning + tutti i test. Da eseguire prima di ogni merge.
set -euo pipefail
cd "$(dirname "$0")/.."
dotnet build AgentTeam.slnx -warnaserror -nologo -v q
# exit code 8 = progetto di test senza test (ancora vuoto): non è un errore
dotnet test --solution AgentTeam.slnx --no-build --ignore-exit-code 8
