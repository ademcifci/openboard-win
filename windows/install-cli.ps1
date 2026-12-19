# Installs openboard.exe from a Release build into %USERPROFILE%\.local\bin
param(
    [string]$SourceDir = ""
)

$ErrorActionPreference = "Stop"
$repo = Split-Path $PSScriptRoot -Parent
$core = Join-Path $repo "full"
$defaultExe = Join-Path $core "target\release\openboard.exe"

if ([string]::IsNullOrWhiteSpace($SourceDir)) {
    if (-not (Test-Path $defaultExe)) {
        Write-Host "Building openboard CLI (release)…"
        Push-Location $core
        try {
            & cargo build --release --bin openboard
            if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        } finally {
            Pop-Location
        }
    }

    $exeSource = $defaultExe
} else {
    $exeSource = Join-Path $SourceDir "openboard.exe"
}

if (-not (Test-Path $exeSource)) {
    throw "openboard.exe not found at $exeSource — run .\build.ps1 first."
}

$bin = Join-Path $env:USERPROFILE ".local\bin"
New-Item -ItemType Directory -Force -Path $bin | Out-Null
$dest = Join-Path $bin "openboard.exe"
Copy-Item -Force $exeSource $dest
Write-Host "Installed $dest"
Write-Host "Add to PATH if needed: $bin"