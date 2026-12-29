#!/usr/bin/env bash
# Quality gate: build with no warnings + all tests. Run before every merge.
#
#   ./scripts/check.sh            browser tests (tests/AgentTeam.Board.Tests) are reported as skipped
#   ./scripts/check.sh --browser  installs Playwright Chromium once (if missing) and runs them too;
#                                 a browser that cannot start is then a failure, not a skip. They run last, on their
#                                 own: two test summaries, and the first one still counts them as skipped
#   ./scripts/check.sh --dist     also publishes the self-contained executable of this platform and runs it
#   ./scripts/check.sh --docker   also builds the Docker image and runs it (Docker required)
#   (flags can be combined; the install.sh tests always run)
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

# The browser tests run after everything else, not beside it: the load from Chromium makes timing tests of the other
# projects fail (T-47). So the first run always skips them. Both runs happen even if the first one fails.
# exit code 8 = test project with no tests (still empty): not an error
failed=0
AGENT_TEAM_BROWSER_TESTS=skip dotnet test --solution AgentTeam.slnx --no-build --ignore-exit-code 8 || failed=1
if [[ $browser -eq 1 ]]; then
    first=$([[ $failed -eq 0 ]] && echo passed || echo FAILED)
    echo "All projects without the browser tests: $first. Now tests/AgentTeam.Board.Tests with the browser."
    AGENT_TEAM_BROWSER_TESTS=require dotnet test --project tests/AgentTeam.Board.Tests/AgentTeam.Board.Tests.csproj --no-build || failed=1
    # Said again at the end: the last summary above is only the browser run's.
    echo "All projects without the browser tests: $first."
fi
exit $failed
