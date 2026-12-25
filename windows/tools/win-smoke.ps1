# Build, CLI smoke, UI launch probe, and optional board navigation self-test.
param(
    [int]$UiSeconds = 5,
    [switch]$SkipUi,
    [switch]$Debug,
    [switch]$NoBuild  # use the existing build (test-sandbox.ps1: the sandbox has no Rust toolchain)
)

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "test-app.ps1")
Stop-StaleTestApp
$windows = Split-Path $PSScriptRoot -Parent
Set-Location $windows

if (-not $NoBuild) {
    Write-Host "Building…"
    & .\build.ps1 -Debug:$Debug
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

$configuration = if ($Debug) { "Debug" } else { "Release" }
$out = Join-Path $windows "OpenBoard.Win\bin\x64\$configuration\net10.0-windows10.0.26100.0\win-x64"
$cli = Join-Path $out "openboard.exe"
$ui = Join-Path $out "OpenBoard.Win.exe"

$testRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("openboard-smoke-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $testRoot | Out-Null
$previousLocalAppData = $env:LOCALAPPDATA
$previousPreferencesDir = $env:OPENBOARD_PREFERENCES_DIR
$previousSelfTest = $env:OPENBOARD_NAV_SELFTEST
$previousSelfTestLog = $env:OPENBOARD_NAV_SELFTEST_LOG
$previousTheme = $env:OPENBOARD_APP_THEME
$previousWidth = $env:OPENBOARD_NAV_SELFTEST_WIDTH
try {
    $env:LOCALAPPDATA = $testRoot
    $env:OPENBOARD_PREFERENCES_DIR = $testRoot
    $store = Join-Path $testRoot "OpenBoard\OpenBoard.sqlite"
    Write-Host "Isolated data: $testRoot"
    & dotnet run --project (Join-Path $PSScriptRoot "DumpProjects\DumpProjects.csproj") -- --seed $store
    if ($LASTEXITCODE -ne 0) { throw "Could not seed the isolated store" }

    Write-Host "Due-date presets…"
    & dotnet run --project (Join-Path $PSScriptRoot "PresetCheck\PresetCheck.csproj")
    if ($LASTEXITCODE -ne 0) { throw "PresetCheck failed" }

    Write-Host "CLI projects…"
    & $cli projects | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "openboard.exe projects failed" }

if (-not $SkipUi) {
    if (-not (Test-Path -LiteralPath $ui)) { throw "Windows executable not found: $ui" }
    Push-Location $out
    $env:OPENBOARD_NAV_SELFTEST = "1"
    $navFailures = @() # every pass runs, so one run reports every failure
    foreach ($theme in @("light", "dark")) {
        foreach ($width in @(2560, 1320, 800)) {
            $env:OPENBOARD_APP_THEME = $theme
            $env:OPENBOARD_NAV_SELFTEST_WIDTH = "$width"
            $env:OPENBOARD_NAV_SELFTEST_LOG = Join-Path $testRoot "navigation-$theme-$width.log"
            Write-Host "Navigation and dialog self-test ($theme, width $width)…"
            $nav = Start-Process -FilePath $ui -PassThru -WindowStyle Hidden
            Register-TestApp $nav
            if (-not $nav.WaitForExit(360000)) {
                Stop-Process -Id $nav.Id -Force
                $navFailures += "$theme-$width timed out after 360 s"
                Unregister-TestApp
                continue
            }
            Unregister-TestApp
            if ($nav.ExitCode -ne 0) {
                $why = Select-String -LiteralPath $env:OPENBOARD_NAV_SELFTEST_LOG -Pattern '^failed:' -ErrorAction SilentlyContinue | Select-Object -First 1
                $navFailures += "$theme-$width exit $($nav.ExitCode): $($why.Line) See $env:OPENBOARD_NAV_SELFTEST_LOG"
                continue
            }
            Get-Content -LiteralPath $env:OPENBOARD_NAV_SELFTEST_LOG
        }
    }
    Remove-Item Env:\OPENBOARD_NAV_SELFTEST -ErrorAction SilentlyContinue
    if ($navFailures) { throw "Board navigation self-test failed: $($navFailures -join '; ')" }

    Write-Host "UI launch (${UiSeconds}s)…"
    $p = Start-Process -FilePath $ui -PassThru -WindowStyle Hidden
    Register-TestApp $p
    Start-Sleep -Seconds $UiSeconds
    if (-not $p.HasExited) {
        Stop-Process -Id $p.Id -Force
        Unregister-TestApp
        Write-Host "UI still running after $UiSeconds s (ok)."
    }
    else {
        Write-Warning "UI exited with code $($p.ExitCode) — see $env:TEMP\OpenBoard-win-crash.log"
        exit 1
    }
    Pop-Location
}

Write-Host "Smoke passed."
} finally {
    Stop-StaleTestApp
    $env:LOCALAPPDATA = $previousLocalAppData
    $env:OPENBOARD_PREFERENCES_DIR = $previousPreferencesDir
    $env:OPENBOARD_NAV_SELFTEST = $previousSelfTest
    $env:OPENBOARD_NAV_SELFTEST_LOG = $previousSelfTestLog
    $env:OPENBOARD_APP_THEME = $previousTheme
    $env:OPENBOARD_NAV_SELFTEST_WIDTH = $previousWidth
}
