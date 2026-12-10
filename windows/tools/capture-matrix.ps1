# Visual spot-check matrix: launch OpenBoard, capture wide/narrow window PNGs (light + dark).
param(
    [string]$OutDir = "$env:TEMP\OpenBoard-shots\matrix",
    [int]$WarmupSeconds = 4,
    [switch]$LightOnly
)

$ErrorActionPreference = "Stop"
$windows = Split-Path $PSScriptRoot -Parent
$toolDir = $PSScriptRoot
$build = Join-Path $windows "build.ps1"
$winShotProj = Join-Path $toolDir "WinShot\WinShot.csproj"

& $build
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

dotnet build $winShotProj -c Release -v q | Out-Null
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$out = Join-Path $windows "OpenBoard.Win\bin\x64\Release\net10.0-windows10.0.26100.0\win-x64"
$ui = Join-Path $out "OpenBoard.Win.exe"
if (-not (Test-Path $ui)) { throw "OpenBoard.Win.exe not found" }

function Shot($label, $w, $h) {
    $file = Join-Path $OutDir "$label.png"
    $args = @("OpenBoard.Win", $file, "--size", "$w", "$h")
    & dotnet run --project $winShotProj -c Release --no-build -- @args | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Capture failed: $label" }
    Write-Host "Saved $file"
}

function RunThemePass([string]$themeName) {
    Get-Process OpenBoard.Win -ErrorAction SilentlyContinue | Stop-Process -Force
    $env:OPENBOARD_APP_THEME = $themeName
    $env:OPENBOARD_CAPTURE_PREP = "1"
    $proc = Start-Process -FilePath $ui -PassThru
    Start-Sleep -Seconds $WarmupSeconds

    $prefix = $themeName
    Shot "$prefix-home-wide" 1280 840
    Shot "$prefix-home-narrow" 880 640
    Shot "$prefix-board-wide" 1280 840
    Shot "$prefix-board-list-inspector" 900 720
    Shot "$prefix-board-list-narrow" 760 640

    if (-not $proc.HasExited) {
        Stop-Process -Id $proc.Id -Force
    }
}

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
RunThemePass "light"
if (-not $LightOnly) {
    RunThemePass "dark"
}

Remove-Item Env:\OPENBOARD_CAPTURE_PREP -ErrorAction SilentlyContinue
Remove-Item Env:\OPENBOARD_APP_THEME -ErrorAction SilentlyContinue
Write-Host "Matrix captures in $OutDir"