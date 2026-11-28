#!/usr/bin/env bash
# Quality gate: build with no warnings + all tests. Run before every merge.
set -euo pipefail
cd "$(dirname "$0")/.."
dotnet build AgentTeam.slnx -warnaserror -nologo -v q
# exit code 8 = test project with no tests (still empty): not an error
dotnet test --solution AgentTeam.slnx --no-build --ignore-exit-code 8
