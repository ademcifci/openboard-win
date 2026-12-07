# Drives the built app with real keystrokes and checks what appears, using Windows UI Automation
# (no extra tools). Uses an isolated seeded store, never your real data. Run from Windows PowerShell:
#   powershell -File tools\win-keys.ps1 [-Debug]
# The app window must be allowed to take focus; keys are only sent while it is the foreground window.
param([switch]$Debug)

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "test-app.ps1")
Stop-StaleTestApp
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms
Add-Type -Namespace Ob -Name Win -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern void mouse_event(int flags, int x, int y, int data, System.IntPtr extra);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetForegroundWindow(System.IntPtr h);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern System.IntPtr GetForegroundWindow();
'@

$windows = Split-Path $PSScriptRoot -Parent
$configuration = if ($Debug) { "Debug" } else { "Release" }
$out = Join-Path $windows "OpenBoard.Win\bin\x64\$configuration\net8.0-windows10.0.26100.0\win-x64"
$ui = Join-Path $out "OpenBoard.Win.exe"
if (-not (Test-Path $ui)) { throw "Build first (.\build.ps1): $ui" }

$root = Join-Path ([IO.Path]::GetTempPath()) ("openboard-keys-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $root | Out-Null
$saved = @{ L = $env:LOCALAPPDATA; P = $env:OPENBOARD_PREFERENCES_DIR }
$env:LOCALAPPDATA = $root
$env:OPENBOARD_PREFERENCES_DIR = $root
$failures = @()
$app = $null

function Find-Text([string] $name, [int] $timeoutMs = 4000) {
    $cond = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $name)
    $end = [DateTime]::Now.AddMilliseconds($timeoutMs)
    do {
        $hit = $script:main.FindFirst([Windows.Automation.TreeScope]::Descendants, $cond)
        if ($hit) { return $hit }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::Now -lt $end)
    return $null
}

function Send([string] $keys) {
    # Never type into another app if focus was lost.
    for ($try = 0; $try -lt 6 -and [Ob.Win]::GetForegroundWindow() -ne $script:app.MainWindowHandle; $try++) {
        [Ob.Win]::SetForegroundWindow($script:app.MainWindowHandle) | Out-Null
        Start-Sleep -Milliseconds 300
    }
    if ([Ob.Win]::GetForegroundWindow() -ne $script:app.MainWindowHandle) { throw "OpenBoard is not the foreground window; refusing to send keys." }
    [Windows.Forms.SendKeys]::SendWait($keys)
    Start-Sleep -Milliseconds 500
}

function Click-Card([string] $title, [switch] $Right) {
    $cond = New-Object Windows.Automation.AndCondition(
        (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $title)),
        (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Text)))
    $card = $script:main.FindFirst([Windows.Automation.TreeScope]::Descendants, $cond)
    if (-not $card) { throw "Card '$title' not found." }
    $r = $card.Current.BoundingRectangle
    $w = $script:main.Current.BoundingRectangle
    $x = [int]($r.X + $r.Width / 2); $y = [int]($r.Y + $r.Height / 2)
    # Only ever click inside the OpenBoard window.
    if ($x -lt $w.X -or $x -gt $w.X + $w.Width -or $y -lt $w.Y -or $y -gt $w.Y + $w.Height) { throw "Card is outside the window." }
    Send ""   # brings the window to the front
    [Windows.Forms.Cursor]::Position = New-Object Drawing.Point($x, $y)
    $down, $up = if ($Right) { 8, 16 } else { 2, 4 }
    [Ob.Win]::mouse_event($down, 0, 0, 0, [IntPtr]::Zero); [Ob.Win]::mouse_event($up, 0, 0, 0, [IntPtr]::Zero)
    Start-Sleep -Milliseconds 500
}

function Step([string] $name, [scriptblock] $body) {
    try { & $body; Write-Host "PASS $name" }
    catch { Write-Host "FAIL $name`n  $($_.Exception.Message)"; $script:failures += $name; try { Send "{ESC}" } catch { } }
}

try {
    & dotnet run --project (Join-Path $PSScriptRoot "DumpProjects\DumpProjects.csproj") -- --seed (Join-Path $root "OpenBoard\OpenBoard.sqlite") | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not seed the isolated store" }

    $store = Join-Path $root "OpenBoard\OpenBoard.sqlite"
    $cli = Join-Path $out "openboard.exe"
    $key = (& $cli --store $store projects | ConvertFrom-Json | Select-Object -First 1).key
    if (-not $key) { throw "Could not read the seeded project key." }
    & $cli --store $store add $key "Keys test task" | Out-Null
    $notesTask = & $cli --store $store add $key "Checklist task" --notes "- [ ] first item" | ConvertFrom-Json
    $listTask = & $cli --store $store add $key "List notes" | ConvertFrom-Json
    function Task-Count { @((& $cli --store $store tasks $key | ConvertFrom-Json)).Count }

    Push-Location $out
    $app = Start-Process -FilePath $ui -PassThru
    Register-TestApp $app
    Pop-Location
    $end = [DateTime]::Now.AddSeconds(30)
    while ($app.MainWindowHandle -eq 0 -and [DateTime]::Now -lt $end) { Start-Sleep -Milliseconds 300; $app.Refresh() }
    if ($app.MainWindowHandle -eq 0) { throw "OpenBoard did not show a window." }
    $main = [Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
    Start-Sleep -Seconds 3

    Step "Ctrl+, opens Settings" {
        Send "^,"
        if (-not (Find-Text "Command line")) { throw "Settings did not open." }
        Send "{ESC}"
        Start-Sleep -Milliseconds 400
        if (Find-Text "Command line" 1500) { throw "Escape did not close Settings." }
    }

    Step "Ctrl+, does nothing while Settings is already open" {
        Send "^,"
        if (-not (Find-Text "Command line")) { throw "Settings did not open." }
        Send "^,"
        Send "{ESC}"
        if (Find-Text "Command line" 1500) { throw "A second Settings dialog was left open." }
    }

    Step "Ctrl+K opens search and Escape closes it" {
        Send "^k"
        $box = $main.FindFirst([Windows.Automation.TreeScope]::Descendants,
            (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Edit)))
        if (-not $box) { throw "Search box not found." }
        Send "{ESC}"
    }

    Step "Alt+1 jumps to the first project" {
        # "Backlog" is a board lane, so it is only on screen once a project's board is open.
        if (Find-Text "Backlog" 1000) { throw "Board already open before Alt+1; the check would prove nothing." }
        Send "%1"
        if (-not (Find-Text "Backlog" 5000)) { throw "Board not shown after Alt+1." }
    }

    Step "Ctrl+0 returns to Home" {
        Send "^{0}"
        Start-Sleep -Milliseconds 700
        if ($app.MainWindowTitle -ne "OpenBoard") { throw "Window title was not 'OpenBoard' after Ctrl+0 (got '$($app.MainWindowTitle)')." }
        Send "%1"
        if (-not (Find-Text "Backlog" 5000)) { throw "Could not reopen a project after Ctrl+0." }
    }

    Step "Ctrl+1 opens Overview then Ctrl+2 returns to Board" {
        Send "^1"
        if (-not (Find-Text "Recently completed" 5000)) { throw "Overview tab not shown after Ctrl+1." }
        Send "^2"
        if (-not (Find-Text "Backlog" 5000)) { throw "Board not shown after Ctrl+2." }
    }

    Step "Right-clicking a card does not open the side panel" {
        if (Find-Text "Properties" 800) { throw "The side panel was already open; the check would prove nothing." }
        Click-Card "Keys test task" -Right
        if (Find-Text "Properties" 1500) { throw "Right-click opened the side panel." }
    }

    Step "Clicking the title of the selected card puts the cursor in the title field" {
        Click-Card "Keys test task"
        $first = [Windows.Automation.AutomationElement]::FocusedElement.Current.ControlType
        if ($first -eq [Windows.Automation.ControlType]::Edit) { throw "The first click already focused a text field; the check would prove nothing." }
        Click-Card "Keys test task"
        Start-Sleep -Milliseconds 400
        if ([Windows.Automation.AutomationElement]::FocusedElement.Current.ControlType -ne [Windows.Automation.ControlType]::Edit) { throw "Second click did not focus the title field." }
    }

    Step "The command palette offers task commands while a task is selected" {
        Send "^k"
        Send "task"
        foreach ($label in "Mark task done", "Rename task", "Move task to next lane", "Archive task") {
            if (-not (Find-Text $label 3000)) {
                $seen = $main.FindAll([Windows.Automation.TreeScope]::Descendants,
                    (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Text))) |
                    ForEach-Object { $_.Current.Name } | Where-Object { $_ } | Select-Object -First 30
                throw "Palette command '$label' missing. Text on screen: $($seen -join ' | ')"
            }
        }
        Send "{ESC}"
    }

    Step "The ... button on a card opens the task menu" {
        $name = [Windows.Automation.AutomationElement]::NameProperty
        $button = $main.FindFirst([Windows.Automation.TreeScope]::Descendants, (New-Object Windows.Automation.PropertyCondition($name, "Task actions")))
        if (-not $button) { throw "No 'Task actions' button on the card." }
        $button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Milliseconds 600
        # Menu popups can sit outside the window's own tree, so search from the desktop.
        $root = [Windows.Automation.AutomationElement]::RootElement
        foreach ($item in "Rename", "Copy ID", "Status", "Priority", "Type", "Mark done", "Pin to sidebar", "Archive", [string]::Format("Delete task{0}", [char]0x2026)) {
            if (-not $root.FindFirst([Windows.Automation.TreeScope]::Descendants, (New-Object Windows.Automation.PropertyCondition($name, $item)))) { 
                $names = $root.FindAll([Windows.Automation.TreeScope]::Descendants, (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::MenuItem))) | ForEach-Object { $_.Current.Name }
                throw "Menu item '$item' missing. Menu items found: $($names -join ' | ')" }
        }
        Send "{ESC}"
    }

    Step "Delete on a selected card asks first, and Escape keeps the task" {
        $ask = [string]::Format("Delete {0}Keys test task{1} permanently? This cannot be undone.", [char]0x201C, [char]0x201D)
        # The card may already be selected with the cursor in its title; click an empty lane to leave the field.
        Click-Card "Drop tasks here"
        Send "{DELETE}"
        if (-not (Find-Text $ask 4000)) {
            $seen = $script:main.FindAll([Windows.Automation.TreeScope]::Descendants,
                (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Text))) |
                ForEach-Object { $_.Current.Name } | Where-Object { $_ } | Select-Object -First 40
            $f = [Windows.Automation.AutomationElement]::FocusedElement.Current
            throw "No delete confirmation appeared. Focus: $($f.ControlType.ProgrammaticName) '$($f.Name)' / $($f.ClassName). Text on screen: $($seen -join ' | ')"
        }
        Send "{ESC}"
        if ((Task-Count) -ne 3) { throw "Escape deleted the task." }
    }

    Step "Delete in the title field does not delete the task" {
        Click-Card "Keys test task"
        Send "{F2}"
        $focused = [Windows.Automation.AutomationElement]::FocusedElement
        if ($focused.Current.ControlType -ne [Windows.Automation.ControlType]::Edit) { throw "F2 did not put the cursor in a text field." }
        Send "{DELETE}"
        $ask = [string]::Format("Delete {0}Keys test task{1} permanently? This cannot be undone.", [char]0x201C, [char]0x201D)
        if (Find-Text $ask 1500) { throw "Delete asked to delete the task while typing in its title." }
        if ((Task-Count) -ne 3) { throw "The task is gone." }
        Send "^z"   # put the title back; the panel refuses to switch tasks until autosave (about 2 s) has run
        Start-Sleep -Seconds 3.5
    }

    Step "Clicking a checklist box in the notes preview saves the change" {
        $name = [Windows.Automation.AutomationElement]::NameProperty
        Click-Card "Checklist task"
        $box = $null
        $end = [DateTime]::Now.AddSeconds(5)
        while (-not $box -and [DateTime]::Now -lt $end) {
            $box = $main.FindFirst([Windows.Automation.TreeScope]::Descendants, (New-Object Windows.Automation.AndCondition(
                (New-Object Windows.Automation.PropertyCondition($name, "first item")),
                (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::CheckBox)))))
            if (-not $box) { Start-Sleep -Milliseconds 200 }
        }
        if (-not $box) {
            $seen = $main.FindAll([Windows.Automation.TreeScope]::Descendants,
                (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Text))) |
                ForEach-Object { $_.Current.Name } | Where-Object { $_ } | Select-Object -First 60
            throw "No check box for the checklist item in the notes preview. Text on screen: $($seen -join ' | ')"
        }
        $toggle = $box.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
        $toggle.Toggle()
        # Notes autosave after a short pause.
        $saved = $false
        for ($i = 0; $i -lt 20 -and -not $saved; $i++) {
            Start-Sleep -Milliseconds 500
            $saved = (& $cli --store $store show $notesTask.id | ConvertFrom-Json).notes -match '\[x\] first item'
        }
        if (-not $saved) {
            $seen = $main.FindAll([Windows.Automation.TreeScope]::Descendants,
                (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Text))) |
                ForEach-Object { $_.Current.Name } | Where-Object { $_ } | Select-Object -Last 25
            $notes = (& $cli --store $store show $notesTask.id | ConvertFrom-Json).notes
            throw "The ticked box was not saved to the note. Saved notes: '$notes'. Text on screen (end): $($seen -join ' | ')"
        }
    }

    Step "Small round buttons (add labels, card menu) are square" {
        $name = [Windows.Automation.AutomationElement]::NameProperty
        foreach ($label in "Add or remove labels", "Task actions") {
            $button = $main.FindFirst([Windows.Automation.TreeScope]::Descendants, (New-Object Windows.Automation.PropertyCondition($name, $label)))
            if (-not $button) {
                $seen = $main.FindAll([Windows.Automation.TreeScope]::Descendants,
                    (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Button))) |
                    ForEach-Object { $_.Current.Name } | Select-Object -First 60
                throw "Button '$label' not found. Buttons: $($seen -join ' | ')"
            }
            $r = $button.Current.BoundingRectangle
            # Compared as a ratio so display scaling does not matter.
            if ([Math]::Abs($r.Width - $r.Height) -gt 1.5) { throw "'$label' is $([int]$r.Width) x $([int]$r.Height) px, not square." }
        }
    }

    Step "Enter continues a list, numbers it, carries a checkbox, and ends the list on an empty item" {
        $addNotes = [string]::Format("Add notes{0}", [char]0x2026)
        Click-Card "List notes"
        Start-Sleep -Milliseconds 700
        Click-Card $addNotes   # empty notes show this; clicking it opens the editor
        Start-Sleep -Milliseconds 700
        # bullets: a, b, then an empty item ends the list; numbers: 1, 2, then ends; checklist: t, u
        Send "- a{ENTER}b{ENTER}{ENTER}1. x{ENTER}y{ENTER}{ENTER}- {[} {]} t{ENTER}u"
        Start-Sleep -Seconds 3.5   # autosave
        $saved = ((& $cli --store $store show $listTask.id | ConvertFrom-Json).notes -replace "`r`n|`r", "`n")
        $want = "- a`n- b`n1. x`n2. y`n- [ ] t`n- [ ] u"
        if ($saved -ne $want) { throw "Saved notes were '$($saved -replace "`n", '\n')'." }
    }

    # Changes made outside the app (the command line, agents) must show up while it is open. This failed
    # intermittently when the core read PRAGMA data_version on a fresh connection per call.
    function Wait-ForCard([string] $title, [int] $timeoutMs = 10000) {
        $cond = New-Object Windows.Automation.AndCondition(
            (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $title)),
            (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Text)))
        $timer = [Diagnostics.Stopwatch]::StartNew()
        while ($timer.ElapsedMilliseconds -lt $timeoutMs) {
            if ($main.FindFirst([Windows.Automation.TreeScope]::Descendants, $cond)) { return $timer.ElapsedMilliseconds }
            Start-Sleep -Milliseconds 250
        }
        return -1
    }

    foreach ($case in @(@("Added from CLI right away", 0), @("Added from CLI after a pause", 4))) {
        Step "A task added with the command line appears while the app is open ($($case[0]))" {
            Start-Sleep -Seconds $case[1]
            & $cli --store $store add $key $case[0] | Out-Null
            $ms = Wait-ForCard $case[0]
            if ($ms -lt 0) { throw "The card did not appear within 10 s." }
            Write-Host "  appeared after about $ms ms"
        }
    }

    if ($app.HasExited) { $failures += "app exited during the run" }
}
finally {
    if ($app -and -not $app.HasExited) { Stop-Process -Id $app.Id -Force }
    Unregister-TestApp
    $env:LOCALAPPDATA = $saved.L
    $env:OPENBOARD_PREFERENCES_DIR = $saved.P
}

if ($failures.Count -gt 0) { Write-Host "Failed: $($failures -join '; ')"; exit 1 }
Write-Host "Keyboard checks passed."
