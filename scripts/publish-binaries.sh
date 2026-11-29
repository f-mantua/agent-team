#!/usr/bin/env bash
# Publishes the `team` CLI as self-contained single-file executables (specs/003 R5).
# Usage: ./scripts/publish-binaries.sh <version> [rid...]   (default: all five platforms)
# Output: dist/team-<rid>[.exe] and dist/SHA256SUMS (outside version control).
set -euo pipefail
cd "$(dirname "$0")/.."

version="${1:?usage: $0 <version> [rid...]}"
shift
rids=("$@")
[[ ${#rids[@]} -gt 0 ]] || rids=(linux-x64 linux-arm64 osx-x64 osx-arm64 win-x64)
out="${AGENT_TEAM_DIST_DIR:-dist}"
mkdir -p "$out"

for rid in "${rids[@]}"; do
    work="$(mktemp -d)"
    dotnet publish src/AgentTeam.Cli -c Release -r "$rid" --self-contained -nologo -v q \
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
        -p:EnableCompressionInSingleFile=true -p:PackAsTool=false -p:DebugType=none \
        -p:Version="$version" -o "$work"
    ext=""
    [[ "$rid" == win-* ]] && ext=".exe"
    mv "$work/team$ext" "$out/team-$rid$ext"
    rm -rf "$work"
    echo "published $out/team-$rid$ext"
done

# One line per executable present in the folder, in sha256sum format.
(
    cd "$out"
    files=(team-*)
    if command -v sha256sum >/dev/null; then sha256sum "${files[@]}"; else shasum -a 256 "${files[@]}"; fi
) > "$out/SHA256SUMS.tmp"
mv "$out/SHA256SUMS.tmp" "$out/SHA256SUMS"
echo "wrote $out/SHA256SUMS"
