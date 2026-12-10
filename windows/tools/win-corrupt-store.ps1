# Launches OpenBoard against a damaged SQLite file and checks the blocking startup dialog.
param([switch]$Debug)

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "test-app.ps1")
Stop-StaleTestApp
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes

$windows = Split-Path $PSScriptRoot -Parent
$configuration = if ($Debug) { "Debug" } else { "Release" }
$out = Join-Path $windows "OpenBoard.Win\bin\x64\$configuration\net10.0-windows10.0.26100.0\win-x64"
$ui = Join-Path $out "OpenBoard.Win.exe"
if (-not (Test-Path $ui)) { throw "Build first (.\build.ps1): $ui" }

$root = Join-Path ([IO.Path]::GetTempPath()) ("openboard-corrupt-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path (Join-Path $root "OpenBoard") -Force | Out-Null
$store = Join-Path $root "OpenBoard\OpenBoard.sqlite"
Set-Content -LiteralPath $store -Value "not a sqlite database" -NoNewline
$saved = @{ L = $env:LOCALAPPDATA; P = $env:OPENBOARD_PREFERENCES_DIR }
$env:LOCALAPPDATA = $root
$env:OPENBOARD_PREFERENCES_DIR = $root
$app = $null

function Find-DialogText([string] $name, [int] $timeoutMs = 10000) {
    $end = [DateTime]::Now.AddMilliseconds($timeoutMs)
    do {
        $hit = [Windows.Automation.AutomationElement]::RootElement.FindFirst(
            [Windows.Automation.TreeScope]::Descendants,
            (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $name)))
        if ($hit) { return $hit }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::Now -lt $end)
    return $null
}

try {
    Push-Location $out
    $app = Start-Process -FilePath $ui -PassThru
    Register-TestApp $app
    Pop-Location
    $end = [DateTime]::Now.AddSeconds(25)
    while ($app.MainWindowHandle -eq 0 -and [DateTime]::Now -lt $end) {
        Start-Sleep -Milliseconds 200
        $app.Refresh()
    }

    if (-not (Find-DialogText "Can't open your data")) { throw "Startup dialog title was not shown." }
    if (-not (Find-DialogText "Try again")) { throw "Try again button was not found." }
    $quit = Find-DialogText "Quit OpenBoard"
    if (-not $quit) { throw "Quit OpenBoard button was not found." }

    # Desktop-root buttons on ContentDialog are often named from their label.
    $desktop = [Windows.Automation.AutomationElement]::RootElement
    $quitButton = $desktop.FindFirst([Windows.Automation.TreeScope]::Descendants,
        (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, "Quit OpenBoard")))
    $quitButton.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 800
    if (-not $app.HasExited) {
        Stop-Process -Id $app.Id -Force
        throw "App did not exit after Quit OpenBoard."
    }
    Write-Host "Corrupt store dialog checks passed."
}
finally {
    if ($app -and -not $app.HasExited) { Stop-Process -Id $app.Id -Force }
    Unregister-TestApp
    $env:LOCALAPPDATA = $saved.L
    $env:OPENBOARD_PREFERENCES_DIR = $saved.P
    Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
}