# Installs the `team` command (Agent Team CLI) on Windows from the GitHub releases, without admin rights and without .NET.
#
#   irm https://raw.githubusercontent.com/f-mantua/agent-team/main/install.ps1 | iex
#   & ([scriptblock]::Create((irm https://raw.githubusercontent.com/f-mantua/agent-team/main/install.ps1))) 0.2.0
#
# Variables: AGENT_TEAM_VERSION (default: latest; an argument wins), AGENT_TEAM_INSTALL_DIR
# (default %LOCALAPPDATA%\Programs\agent-team), AGENT_TEAM_RELEASE_URL (default https://github.com/f-mantua/agent-team/releases).
# The script never changes PATH; it prints the command to do it instead.
param([string]$Version)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

# throw, not exit: with `irm | iex` an exit would close the user's PowerShell window.
function Fail([string]$message) {
    throw "install.ps1: $message"
}

if (-not $Version) { $Version = $env:AGENT_TEAM_VERSION }
if (-not $Version) { $Version = 'latest' }
$Version = $Version.TrimStart('v')
$base = if ($env:AGENT_TEAM_RELEASE_URL) { $env:AGENT_TEAM_RELEASE_URL.TrimEnd('/') } else { 'https://github.com/f-mantua/agent-team/releases' }
$dir = if ($env:AGENT_TEAM_INSTALL_DIR) { $env:AGENT_TEAM_INSTALL_DIR } else { Join-Path $env:LOCALAPPDATA 'Programs\agent-team' }

$arch = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture
if ($arch -ne [System.Runtime.InteropServices.Architecture]::X64 -and $arch -ne [System.Runtime.InteropServices.Architecture]::Arm64) {
    Fail "unsupported system: Windows $arch. Supported: win-x64 (also runs on Windows on Arm through emulation)."
}
$asset = 'team-win-x64.exe'
$url = if ($Version -eq 'latest') { "$base/latest/download" } else { "$base/download/v$Version" }

try { New-Item -ItemType Directory -Force -Path $dir | Out-Null } catch { Fail "cannot create the install folder $dir." }
$tmp = Join-Path $dir ".team-download-$PID.exe"
$sums = Join-Path $dir ".team-sums-$PID"
try { [IO.File]::WriteAllText($sums, '') } catch { Fail "the install folder $dir is not writable. Choose another one with AGENT_TEAM_INSTALL_DIR." }

try {
    Write-Output "Downloading $asset ($Version) from $url"
    try { Invoke-WebRequest -UseBasicParsing -Uri "$url/$asset" -OutFile $tmp } catch { Fail "download failed: $url/$asset (version $Version). Check the version and your connection." }
    try { Invoke-WebRequest -UseBasicParsing -Uri "$url/SHA256SUMS" -OutFile $sums } catch { Fail "download failed: $url/SHA256SUMS (version $Version)." }

    $expected = $null
    foreach ($line in Get-Content $sums) {
        $parts = $line -split '\s+', 2
        if ($parts.Count -eq 2 -and $parts[1].TrimStart('*') -eq $asset) { $expected = $parts[0].ToLowerInvariant() }
    }
    if (-not $expected) { Fail "no checksum for $asset in SHA256SUMS; nothing was installed." }
    $actual = (Get-FileHash -Algorithm SHA256 $tmp).Hash.ToLowerInvariant()
    if ($expected -ne $actual) { Fail "checksum mismatch for $asset (expected $expected, got $actual); nothing was installed." }

    $target = Join-Path $dir 'team.exe'
    Move-Item -Force $tmp $target
}
finally {
    Remove-Item -Force -ErrorAction SilentlyContinue $tmp, $sums
}

$installed = try { (& $target --version) } catch { $Version }
Write-Output "Installed team $installed in $dir"

$userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
if (-not (($env:Path + ';' + $userPath) -split ';' | Where-Object { $_.TrimEnd('\') -ieq $dir.TrimEnd('\') })) {
    Write-Output ""
    Write-Output "$dir is not on your PATH. To add it for your user, run this once and open a new terminal:"
    Write-Output "  [Environment]::SetEnvironmentVariable('Path', [Environment]::GetEnvironmentVariable('Path', 'User') + ';$dir', 'User')"
}

Write-Output @'

Next steps:
  1. Start the server once, outside any agent session:
       docker compose up -d      (with the compose.yaml of the repository)
     or, in a terminal of its own:
       team serve
  2. In your project folder (a git repository):
       team init --name <project>
  Docs: https://github.com/f-mantua/agent-team#readme
'@
