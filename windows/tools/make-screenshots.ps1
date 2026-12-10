# Takes the README screenshots from the built app (build first: .\build.ps1), in light and dark, using
# samples\sample-data.json in an isolated store. Never touches your real data.
#   powershell -File tools\make-screenshots.ps1 [-OutDir windows\shots]
param([string]$OutDir = "")

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "test-app.ps1")
Stop-StaleTestApp
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms
Add-Type -Namespace Ob -Name Win -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetForegroundWindow(System.IntPtr h);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern void mouse_event(int flags, int x, int y, int data, System.IntPtr extra);
'@
$windows = Split-Path $PSScriptRoot -Parent
if (-not $OutDir) { $OutDir = Join-Path $windows "shots" }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$out = Join-Path $windows "OpenBoard.Win\bin\x64\Release\net10.0-windows10.0.26100.0\win-x64"
$ui = Join-Path $out "OpenBoard.Win.exe"
if (-not (Test-Path $ui)) { throw "Build first (.\build.ps1): $ui" }
$sample = Join-Path (Split-Path $windows -Parent) "samples\sample-data.json"
$shot = Join-Path $PSScriptRoot "WinShot\WinShot.csproj"
& dotnet build $shot -c Release -v q | Out-Null

$saved = @{ L = $env:LOCALAPPDATA; P = $env:OPENBOARD_PREFERENCES_DIR; T = $env:OPENBOARD_APP_THEME }
$script:app = $null
function Send([string]$keys) { [Ob.Win]::SetForegroundWindow($script:app.MainWindowHandle) | Out-Null; Start-Sleep -Milliseconds 300; [Windows.Forms.SendKeys]::SendWait($keys); Start-Sleep -Milliseconds 900 }
function Find-Named([string]$name, $type = $null) {
    $c = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $name)
    $script:main.FindFirst([Windows.Automation.TreeScope]::Descendants, $c)
}
function Click-Text([string]$title) {
    $e = Find-Named $title
    if (-not $e) { throw "'$title' not found" }
    $r = $e.Current.BoundingRectangle
    [Ob.Win]::SetForegroundWindow($script:app.MainWindowHandle) | Out-Null; Start-Sleep -Milliseconds 300
    [Windows.Forms.Cursor]::Position = New-Object Drawing.Point([int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2))
    [Ob.Win]::mouse_event(2, 0, 0, 0, [IntPtr]::Zero); [Ob.Win]::mouse_event(4, 0, 0, 0, [IntPtr]::Zero)
    Start-Sleep -Milliseconds 1200
}
function Snap([string]$name) {
    [Windows.Forms.Cursor]::Position = New-Object Drawing.Point(2, 2); Start-Sleep -Milliseconds 800  # no hover tooltips
    & dotnet run --project $shot -c Release --no-build -- OpenBoard.Win (Join-Path $OutDir "$name.png") --size 1280 800 | Out-Null
    Write-Host "saved $name"
}

try {
    foreach ($theme in "light", "dark") {
        $root = Join-Path ([IO.Path]::GetTempPath()) ("openboard-shots-" + [guid]::NewGuid().ToString("N"))
        New-Item -ItemType Directory -Path $root | Out-Null
        $env:LOCALAPPDATA = $root; $env:OPENBOARD_PREFERENCES_DIR = $root; $env:OPENBOARD_APP_THEME = $theme
        & dotnet run --project (Join-Path $PSScriptRoot "DumpProjects\DumpProjects.csproj") -- --import (Join-Path $root "OpenBoard\OpenBoard.sqlite") $sample | Out-Null
        Push-Location $out
        $script:app = Start-Process -FilePath $ui -PassThru
        Register-TestApp $script:app
        Pop-Location
        $end = [DateTime]::Now.AddSeconds(30)
        while ($script:app.MainWindowHandle -eq 0 -and [DateTime]::Now -lt $end) { Start-Sleep -Milliseconds 300; $script:app.Refresh() }
        $script:main = [Windows.Automation.AutomationElement]::FromHandle($script:app.MainWindowHandle)
        Start-Sleep -Seconds 3
        Send "^0"; Snap "$theme-home"
        Send "%1"; Snap "$theme-board"
        Send "^k"; Snap "$theme-command-bar"; Send "{ESC}"
        Click-Text "Smooth drop animation on the board"; Snap "$theme-board-task"
        Send "{ESC}"
        Click-Text "Modules"; Snap "$theme-modules"
        Click-Text "Labels"; Snap "$theme-labels"
        Send "%1"
        Click-Text "Kanban"; Click-Text "List"; Snap "$theme-list"
        Stop-Process -Id $script:app.Id -Force; Unregister-TestApp
        Start-Sleep -Seconds 1
    }
}
finally {
    if ($script:app -and -not $script:app.HasExited) { Stop-Process -Id $script:app.Id -Force }
    Unregister-TestApp
    $env:LOCALAPPDATA = $saved.L; $env:OPENBOARD_PREFERENCES_DIR = $saved.P; $env:OPENBOARD_APP_THEME = $saved.T
}
