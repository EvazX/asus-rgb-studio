param(
    [string]$Version = "v0.1.4"
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$Zip = Join-Path $RepoRoot "release\asus-rgb-studio-$Version.zip"

if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
    throw "GitHub CLI is required for release upload. Install it, reopen PowerShell, then run this script again."
}

if (-not (Test-Path $Zip)) {
    throw "Release ZIP not found: $Zip. Run build_release.ps1 first."
}

$notes = @"
ASUS Keyboard FX + Ambilight $Version

Highlights:
- new glass interface: now-playing card with keyboard preview, animated effect grid, favorites
- game themes that start with their game (Cyberpunk 2077, GTA, Forza, Minecraft, Valorant, LoL, CS2, Elden Ring...)
- GTA Wanted: Ambilight with police flashes when wanted stars show (reads screen pixels only, no game memory)
- other RGB hardware through OpenRGB and WLED (outputs.json, see README)
- fixes: HID device auto-detection, no hard-coded paths, Python check in the installer
- self-contained Windows package, tray/flyout control app

Install with one PowerShell command:
Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force; irm https://raw.githubusercontent.com/EvazX/asus-rgb-studio/master/install.ps1 | iex
"@

# Windows PowerShell turns gh's "release not found" on stderr into a terminating error under Stop.
$ErrorActionPreference = "Continue"
gh release view $Version *> $null
$exists = $LASTEXITCODE -eq 0
$ErrorActionPreference = "Stop"
if (-not $exists) {
    gh release create $Version $Zip --title "ASUS Keyboard FX + Ambilight $Version" --notes $notes
}
else {
    gh release upload $Version $Zip --clobber
}

Write-Host "GitHub release asset published: $Zip" -ForegroundColor Green
