#!/bin/sh
# Installs the `team` command (Agent Team CLI) from the GitHub releases, without root and without .NET.
#
#   curl -fsSL https://raw.githubusercontent.com/f-mantua/agent-team/main/install.sh | sh
#   curl -fsSL https://raw.githubusercontent.com/f-mantua/agent-team/main/install.sh | sh -s -- 0.2.0
#
# Variables: AGENT_TEAM_VERSION (default: latest; an argument wins), AGENT_TEAM_INSTALL_DIR (default ~/.local/bin),
# AGENT_TEAM_RELEASE_URL (default https://github.com/f-mantua/agent-team/releases).
# The script never changes PATH or shell profiles; it prints what to add instead.
set -eu

fail() {
    echo "install.sh: $*" >&2
    exit 1
}

version="${1:-${AGENT_TEAM_VERSION:-latest}}"
version="${version#v}"
base="${AGENT_TEAM_RELEASE_URL:-https://github.com/f-mantua/agent-team/releases}"
dir="${AGENT_TEAM_INSTALL_DIR:-$HOME/.local/bin}"

os="$(uname -s)"
arch="$(uname -m)"
case "$os" in
    Linux) os=linux ;;
    Darwin) os=osx ;;
    *) os="" ;;
esac
case "$arch" in
    x86_64 | amd64) arch=x64 ;;
    aarch64 | arm64) arch=arm64 ;;
    *) arch="" ;;
esac
if [ -z "$os" ] || [ -z "$arch" ]; then
    fail "unsupported system: $(uname -s) $(uname -m). Supported: linux-x64, linux-arm64, osx-x64, osx-arm64 (Windows: use install.ps1)."
fi
asset="team-$os-$arch"

if [ "$version" = latest ]; then
    url="$base/latest/download"
else
    url="$base/download/v$version"
fi

if command -v curl >/dev/null 2>&1; then
    download() { curl -fsSL -o "$2" "$1"; }
elif command -v wget >/dev/null 2>&1; then
    download() { wget -q -O "$2" "$1"; }
else
    fail "curl or wget is needed to download team."
fi
if command -v sha256sum >/dev/null 2>&1; then
    sha256() { sha256sum "$1" | cut -d ' ' -f 1; }
elif command -v shasum >/dev/null 2>&1; then
    sha256() { shasum -a 256 "$1" | cut -d ' ' -f 1; }
else
    fail "sha256sum or shasum is needed to verify the download; nothing was installed."
fi

mkdir -p "$dir" 2>/dev/null || fail "cannot create the install folder $dir."
[ -w "$dir" ] || fail "the install folder $dir is not writable. Choose another one with AGENT_TEAM_INSTALL_DIR."

# Temporary files next to the target, so that the final move is atomic; removed on any exit.
tmp="$dir/.team-download-$$"
sums="$dir/.team-sums-$$"
trap 'rm -f "$tmp" "$sums"' EXIT INT TERM

echo "Downloading $asset ($version) from $url"
download "$url/$asset" "$tmp" || fail "download failed: $url/$asset (version $version). Check the version and your connection."
download "$url/SHA256SUMS" "$sums" || fail "download failed: $url/SHA256SUMS (version $version)."

expected="$(awk -v f="$asset" '$2 == f || $2 == "*" f { print $1 }' "$sums")"
[ -n "$expected" ] || fail "no checksum for $asset in SHA256SUMS; nothing was installed."
actual="$(sha256 "$tmp")"
[ "$expected" = "$actual" ] || fail "checksum mismatch for $asset (expected $expected, got $actual); nothing was installed."

chmod +x "$tmp"
if [ "$os" = osx ] && command -v xattr >/dev/null 2>&1; then
    xattr -d com.apple.quarantine "$tmp" 2>/dev/null || true
fi
mv -f "$tmp" "$dir/team"

installed="$("$dir/team" --version 2>/dev/null || echo "$version")"
echo "Installed team $installed in $dir"

case ":$PATH:" in
    *":$dir:"*) ;;
    *)
        echo ""
        echo "$dir is not on your PATH. Add this line to your shell profile (~/.bashrc, ~/.zshrc, ...) and open a new terminal:"
        echo "  export PATH=\"$dir:\$PATH\""
        ;;
esac

cat <<'EOF'

Next steps:
  1. Start the server once, outside any agent session:
       docker compose up -d      (with the compose.yaml of the repository)
     or, in a terminal of its own:
       team serve
  2. In your project folder (a git repository):
       team init --name <project>
  Docs: https://github.com/f-mantua/agent-team#readme
EOF
