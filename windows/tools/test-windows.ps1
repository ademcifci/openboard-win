# Runs Windows port checks: Rust core, Shell xUnit, PresetCheck, BackupCheck, SyncCheck; optional UI (build + smoke + keys).
param([switch]$Ui, [switch]$Debug, [switch]$Narrow, [switch]$CorruptStore, [switch]$Installers, [switch]$Mcp)

$ErrorActionPreference = "Stop"
$windows = Split-Path $PSScriptRoot -Parent
$repo = Split-Path $windows -Parent
$core = Join-Path $repo "core"

Write-Host "Rust core…"
Push-Location $core
$nativeErrors = $ErrorActionPreference
try {
    # `cargo test` writes progress to stderr; that must not abort the script under $ErrorActionPreference Stop.
    $ErrorActionPreference = "Continue"
    & cargo test
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    # Our sync lives in plugins\sync; its tests include the ones that need the core's migrations.
    Set-Location (Join-Path $repo "plugins\sync")
    & cargo test
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    & cargo test --features sync-net
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
} finally {
    $ErrorActionPreference = $nativeErrors
    Pop-Location
}

Write-Host "Shell unit tests…"
$shellTests = Join-Path $windows "tests\OpenBoard.Shell.Tests\OpenBoard.Shell.Tests.csproj"
& dotnet test $shellTests
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "PresetCheck…"
& dotnet run --project (Join-Path $PSScriptRoot "PresetCheck\PresetCheck.csproj")
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "BackupCheck…"
& dotnet run --project (Join-Path $PSScriptRoot "BackupCheck\BackupCheck.csproj")
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# Needs the DLL with sync-net: run .\build.ps1 first (it copies the DLL to runtimes\).
Write-Host "SyncCheck…"
& dotnet run --project (Join-Path $PSScriptRoot "SyncCheck\SyncCheck.csproj")
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

if ($Mcp) {
    Push-Location $windows
    try {
        & .\build.ps1 -Debug:$Debug
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        & .\tools\win-mcp-smoke.ps1 -Debug:$Debug
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    } finally {
        Pop-Location
    }
}

if ($CorruptStore) {
    Push-Location $windows
    try {
        & .\build.ps1 -Debug:$Debug
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        & .\tools\win-corrupt-store.ps1 -Debug:$Debug
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    } finally {
        Pop-Location
    }
}

if ($Ui) {
    Push-Location $windows
    try {
        & .\build.ps1 -Debug:$Debug
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        & .\tools\win-smoke.ps1 -Debug:$Debug
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        & .\tools\win-keys.ps1 -Debug:$Debug
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        & .\tools\win-keys.ps1 -Debug:$Debug -SeedTwo
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        & .\tools\win-mcp-smoke.ps1 -Debug:$Debug
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        if ($Narrow) {
            & .\tools\win-keys.ps1 -Debug:$Debug -Narrow
            if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        }
    } finally {
        Pop-Location
    }
}

if ($Installers) {
    $dist = Join-Path $windows "dist"
    $setup = Join-Path $dist "OpenBoard-Setup.exe"
    $msi = Get-ChildItem $dist -Filter "OpenBoard-*-win-x64.msi" -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not (Test-Path $setup) -or -not $msi) {
        Write-Error "Missing installer artifacts in dist\. Run .\package.ps1 -Version (from VERSION) -Installer -Msi first."
        exit 1
    }
    Push-Location $windows
    try {
        & .\tools\win-installers.ps1
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    } finally {
        Pop-Location
    }
}

Write-Host "All requested checks passed."