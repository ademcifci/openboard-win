# Runs Windows port checks: Rust core, Shell xUnit, PresetCheck, BackupCheck; optional UI (build + smoke + keys).
param([switch]$Ui, [switch]$Debug)

$ErrorActionPreference = "Stop"
$windows = Split-Path $PSScriptRoot -Parent
$repo = Split-Path $windows -Parent
$core = Join-Path $repo "core"

Write-Host "Rust core…"
Push-Location $core
try {
    & cargo test
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
} finally {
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

if ($Ui) {
    Push-Location $windows
    try {
        & .\build.ps1 -Debug:$Debug
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        & .\tools\win-smoke.ps1 -Debug:$Debug
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        & .\tools\win-keys.ps1 -Debug:$Debug
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    } finally {
        Pop-Location
    }
}

Write-Host "All requested checks passed."