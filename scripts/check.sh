#!/usr/bin/env bash
# Quality gate: build with no warnings + all tests. Run before every merge.
#
#   ./scripts/check.sh            browser tests (tests/AgentTeam.Board.Tests) are reported as skipped
#   ./scripts/check.sh --browser  installs Playwright Chromium once (if missing) and runs them too;
#                                 a browser that cannot start is then a failure, not a skip
#   ./scripts/check.sh --dist     also publishes the self-contained executable of this platform and runs it
#   ./scripts/check.sh --docker   also builds the Docker image and runs it (Docker required)
#   (flags can be combined; the install.sh tests always run)
#
# The tests run in phases, each with its own summary; the last lines have the result of each phase.
set -euo pipefail
cd "$(dirname "$0")/.."

browser=0
export AGENT_TEAM_DIST_TESTS=skip AGENT_TEAM_DOCKER_TESTS=skip
for arg in "$@"; do
    case "$arg" in
        --browser) browser=1 ;;
        --dist) AGENT_TEAM_DIST_TESTS=require ;;
        --docker) AGENT_TEAM_DOCKER_TESTS=require ;;
        *) echo "usage: $0 [--browser] [--dist] [--docker]" >&2; exit 2 ;;
    esac
done

dotnet build AgentTeam.slnx -warnaserror -nologo -v q

if [[ $browser -eq 1 ]]; then
    # The Playwright driver (node + cli.js) ships in the test project's build output.
    out=tests/AgentTeam.Board.Tests/bin/Debug/net11.0/.playwright
    case "$(uname -s)-$(uname -m)" in
        Linux-x86_64) platform=linux-x64 ;;
        Linux-aarch64) platform=linux-arm64 ;;
        Darwin-x86_64) platform=darwin-x64 ;;
        Darwin-arm64) platform=darwin-arm64 ;;
        *) platform=win32_x64 ;;
    esac
    node="$out/node/$platform/node"
    [[ -x "$node" ]] || node="$out/node/$platform/node.exe"
    # On CI runners also install the system libraries Chromium needs (uses sudo).
    "$node" "$out/package/cli.js" install ${CI:+--with-deps} chromium
fi

# The tests run in phases, one after the other (T-47): the load of the other suites makes the wake-up times of LoadTests
# fail, and the load from Chromium those of any suite. Every phase runs, also after one that failed.
failed=0
results=""
phase() {
    local name=$1 result=passed start=$SECONDS
    shift
    echo "== $name"
    "$@" || { result=FAILED; failed=1; }
    results+="   $result  $name ($((SECONDS - start)) s)"$'\n'
}

load=AgentTeam.E2E.Tests.LoadTests
apart=(--filter-not-class "$load")
[[ $browser -eq 0 ]] || apart+=(--filter-not-namespace AgentTeam.Board.Tests)

export AGENT_TEAM_BROWSER_TESTS=skip
# exit code 8 = no tests in a project (still empty, or left to a later phase): not an error here, but one in the others
phase "all suites" dotnet test --solution AgentTeam.slnx --no-build --ignore-exit-code 8 "${apart[@]}"
phase "LoadTests" dotnet test --project tests/AgentTeam.E2E.Tests/AgentTeam.E2E.Tests.csproj --no-build --filter-class "$load"
if [[ $browser -eq 1 ]]; then
    export AGENT_TEAM_BROWSER_TESTS=require
    phase "Board.Tests with the browser" dotnet test --project tests/AgentTeam.Board.Tests/AgentTeam.Board.Tests.csproj --no-build
fi

# Each phase has its own summary above: this one is for all of them.
printf '== check.sh: %s s\n%s' "$SECONDS" "$results"
exit $failed
