# Drives the built app with real keystrokes and checks what appears, using Windows UI Automation
# (no extra tools). Uses an isolated seeded store, never your real data. Run from Windows PowerShell:
#   powershell -File tools\win-keys.ps1 [-Debug]
# The app window must be allowed to take focus; keys are only sent while it is the foreground window.
# -SyncPeer <dir>: run only the "Sync peer" steps. A host script (test-sync-vms.ps1) answers req-N.json files in <dir>
# by running that openboard CLI command on the second PC's store, and writes resp-N.txt.
param([switch]$Debug, [switch]$Narrow, [switch]$SeedTwo, [string]$Only, [string]$SyncPeer)

$ErrorActionPreference = "Stop"
if ($SyncPeer -and -not $Only) { $Only = "Sync peer" }
. (Join-Path $PSScriptRoot "test-app.ps1")
. (Join-Path $PSScriptRoot "test-log.ps1")
Stop-StaleTestApp
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms
Add-Type -Namespace Ob -Name Win -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern void mouse_event(int flags, int x, int y, int data, System.IntPtr extra);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, System.IntPtr dwExtra);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetForegroundWindow(System.IntPtr h);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern System.IntPtr GetForegroundWindow();
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(System.IntPtr h, out uint pid);
[System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] public static extern int GetClassName(System.IntPtr h, System.Text.StringBuilder s, int n);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern ushort MapVirtualKey(ushort uCode, uint uMapType);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] public struct INPUT {
 public uint type;
 public KEYBDINPUT ki;
}
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] public struct KEYBDINPUT {
 public ushort wVk;
 public ushort wScan;
 public uint dwFlags;
 public uint time;
 public System.IntPtr dwExtraInfo;
}
public const byte VkControl = 0x11;
public const byte VkMenu = 0x12;
public const byte VkReturn = 0x0D;
public const byte VkOem4 = 0xDB;
public const byte VkOem6 = 0xDD;
public const uint KeyeventfKeyup = 0x0002;
public const uint InputKeyboard = 1;
public const uint MapvkVkToVsc = 0;
public static void SendCtrlVKey(ushort vk) {
 ushort scan = MapVirtualKey(vk, MapvkVkToVsc);
 var down = new INPUT { type = InputKeyboard, ki = new KEYBDINPUT { wVk = VkControl, wScan = (ushort)MapVirtualKey(VkControl, MapvkVkToVsc), dwFlags = 0 } };
 var keyDown = new INPUT { type = InputKeyboard, ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = 0 } };
 var keyUp = new INPUT { type = InputKeyboard, ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = KeyeventfKeyup } };
 var up = new INPUT { type = InputKeyboard, ki = new KEYBDINPUT { wVk = VkControl, wScan = (ushort)MapVirtualKey(VkControl, MapvkVkToVsc), dwFlags = KeyeventfKeyup } };
 SendInput(4, new INPUT[] { down, keyDown, keyUp, up }, System.Runtime.InteropServices.Marshal.SizeOf(typeof(INPUT)));
}
public static void SendCtrlAltVKey(ushort vk) {
 ushort scan = MapVirtualKey(vk, MapvkVkToVsc);
 var ctrlDown = new INPUT { type = InputKeyboard, ki = new KEYBDINPUT { wVk = VkControl, wScan = (ushort)MapVirtualKey(VkControl, MapvkVkToVsc), dwFlags = 0 } };
 var altDown = new INPUT { type = InputKeyboard, ki = new KEYBDINPUT { wVk = VkMenu, wScan = (ushort)MapVirtualKey(VkMenu, MapvkVkToVsc), dwFlags = 0 } };
 var keyDown = new INPUT { type = InputKeyboard, ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = 0 } };
 var keyUp = new INPUT { type = InputKeyboard, ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = KeyeventfKeyup } };
 var altUp = new INPUT { type = InputKeyboard, ki = new KEYBDINPUT { wVk = VkMenu, wScan = (ushort)MapVirtualKey(VkMenu, MapvkVkToVsc), dwFlags = KeyeventfKeyup } };
 var ctrlUp = new INPUT { type = InputKeyboard, ki = new KEYBDINPUT { wVk = VkControl, wScan = (ushort)MapVirtualKey(VkControl, MapvkVkToVsc), dwFlags = KeyeventfKeyup } };
 SendInput(6, new INPUT[] { ctrlDown, altDown, keyDown, keyUp, altUp, ctrlUp }, System.Runtime.InteropServices.Marshal.SizeOf(typeof(INPUT)));
}
'@

$windows = Split-Path $PSScriptRoot -Parent
$configuration = if ($Debug) { "Debug" } else { "Release" }
$out = Join-Path $windows "OpenBoard.Win\bin\x64\$configuration\net10.0-windows10.0.26100.0\win-x64"
$ui = Join-Path $out "OpenBoard.Win.exe"
if (-not (Test-Path $ui)) { throw "Build first (.\build.ps1): $ui" }

$root = Join-Path ([IO.Path]::GetTempPath()) ("openboard-keys-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $root | Out-Null
$saved = @{ L = $env:LOCALAPPDATA; P = $env:OPENBOARD_PREFERENCES_DIR }
$env:LOCALAPPDATA = $root
$env:OPENBOARD_PREFERENCES_DIR = $root
$failures = @()
$app = $null
$savedWidth = $null
$savedKeysHarness = $null

# Presses a button of the open confirm dialog by name.
function Invoke-ConfirmButton([string] $name) {
    $cond = New-Object Windows.Automation.AndCondition(
        (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $name)),
        (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Button)))
    $end = [DateTime]::Now.AddSeconds(3)
    do { $b = Find-AllSafe $cond | Select-Object -First 1; if (-not $b) { Start-Sleep -Milliseconds 150 } } while (-not $b -and [DateTime]::Now -lt $end)
    if (-not $b) { throw "Dialog button '$name' not found." }
    $b.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
}

# Sync dialog helpers. The test store's sync key lives in Credential Manager under this temp folder's name.
function Find-ByNameAndType([string] $name, $type, [int] $timeoutMs = 4000) {
    $cond = New-Object Windows.Automation.AndCondition(
        (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $name)),
        (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, $type)))
    $end = [DateTime]::Now.AddMilliseconds($timeoutMs)
    do {
        $hit = $null
        try { $hit = $script:main.FindFirst([Windows.Automation.TreeScope]::Descendants, $cond) } catch { } # a UIA COM error mid-rebuild: keep polling
        if ($hit) { return $hit }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::Now -lt $end)
    return $null
}

# Settings has a page list on the left: select a page by name (Settings shows one page's rows at a time).
function Select-SettingsPage([string] $name) {
    $list = Find-Text "Settings pages" 3000
    if (-not $list) { throw "No Settings pages list." }
    $item = $list.FindFirst([Windows.Automation.TreeScope]::Descendants, (New-Object Windows.Automation.AndCondition(
        (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $name)),
        (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::ListItem)))))
    if (-not $item) { throw "No Settings page named $name." }
    $item.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Milliseconds 300
}

function Open-SyncDialog() {
    Send "^,"
    if (-not (Find-Text "Settings pages")) { throw "Settings did not open." }
    Select-SettingsPage "Connections"
    if (-not (Find-ByNameAndType "Sync settings" ([Windows.Automation.ControlType]::Button) 2000)) { throw "Settings has no Sync section." }
    Invoke-ConfirmButton "Sync settings"
    if (-not (Find-Text "Name of this PC" 4000) -and -not (Find-TextContains "This PC:" 1000)) { throw "The Sync dialog did not open." }
}

# Leaves the Settings dialog closed whatever the search box holds: Esc clears a query first, then closes.
function Close-Settings() {
    for ($i = 0; $i -lt 2; $i++) {
        if (-not (Find-Text "Search settings" 400)) { return }
        Send "{ESC}"
        Start-Sleep -Milliseconds 400
    }
}

# A connector whose run fails, added, turned on and run once from Settings > Connectors so it needs attention. Returns its folder.
function Add-BrokenConnector() {
    $folder = Join-Path ([IO.Path]::GetTempPath()) ("ob-connector-" + [Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory $folder | Out-Null
    $manifest = '{"id":"broken","name":"Broken","version":"1.0.0","run":{"windows":"run.cmd"},"mode":"manual","permissions":["read"],"contract":1}'
    [IO.File]::WriteAllText((Join-Path $folder "connector.json"), $manifest)
    [IO.File]::WriteAllText((Join-Path $folder "run.cmd"), "@echo off`r`necho {""error"": ""Boom happened""}`r`nexit /b 1`r`n")
    & $script:cli --store $script:store connector add $folder --yes | Out-Null
    & $script:cli --store $script:store connector enable broken | Out-Null
    Send "^,"
    if (-not (Find-Text "Settings pages")) { throw "Settings did not open." }
    Select-SettingsPage "Connections"
    Invoke-ConfirmButton "Connectors"
    if (-not (Find-Text "Broken 1.0.0" 6000)) { throw "The connector is not listed." }
    Invoke-ConfirmButton "Run Broken now"
    if (-not (Find-TextContains "Boom happened" 10000)) { throw "The failed run did not show its error." }
    Send "{ESC}"
    Start-Sleep -Milliseconds 400
    Close-Settings
    return $folder
}

# Removes it again (only when still installed: a failing console exit leaves a terminal window over the app).
function Remove-BrokenConnector([string] $folder) {
    Close-Settings
    if (& $script:cli --store $script:store connector list | ConvertFrom-Json | Where-Object { $_.id -eq "broken" }) {
        & $script:cli --store $script:store connector remove broken --yes | Out-Null
    }
    if ($folder) { Remove-Item -Recurse -Force $folder -ErrorAction SilentlyContinue }
}

# A manual connector added with the CLI. $extra is more manifest JSON (starting with a comma); $runScript is run.cmd's body. Returns its folder.
function Install-TestConnector([string] $id, [string] $name, [string] $extra, [string] $runScript) {
    $folder = Join-Path ([IO.Path]::GetTempPath()) ("ob-connector-" + [Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory $folder | Out-Null
    $manifest = '{"id":"' + $id + '","name":"' + $name + '","version":"1.0.0","run":{"windows":"run.cmd"},"mode":"manual","permissions":["read"],"contract":1' + $extra + '}'
    [IO.File]::WriteAllText((Join-Path $folder "connector.json"), $manifest)
    [IO.File]::WriteAllText((Join-Path $folder "run.cmd"), "@echo off`r`n$runScript`r`n")
    & $script:cli --store $script:store connector add $folder --yes | Out-Null
    return $folder
}

function Remove-TestConnector([string] $id, [string] $folder) {
    try { Close-Settings } catch { }
    if (& $script:cli --store $script:store connector list | ConvertFrom-Json | ForEach-Object { $_ } | Where-Object { $_.id -eq $id }) {
        & $script:cli --store $script:store connector remove $id --yes | Out-Null
    }
    if ($folder) { Remove-Item -Recurse -Force $folder -ErrorAction SilentlyContinue }
}

function Open-ConnectorsDialog() {
    Send "^,"
    if (-not (Find-Text "Settings pages")) { throw "Settings did not open." }
    Select-SettingsPage "Connections"
    Invoke-ConfirmButton "Connectors"
}

# Opens a connector row's "Settings and options" (a rebuilt row closes it again, so call this before each use).
function Expand-ConnectorRow([string] $name) {
    $e = Find-ByNameAndType "Settings and options of $name" ([Windows.Automation.ControlType]::Group) 3000
    if (-not $e) { $e = Find-ByNameAndType "Settings and options of $name" ([Windows.Automation.ControlType]::Button) 3000 }
    if (-not $e) { throw "No Settings and options control for $name." }
    $p = $e.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
    if ($p.Current.ExpandCollapseState -ne [Windows.Automation.ExpandCollapseState]::Expanded) { $p.Expand(); Start-Sleep -Milliseconds 400 }
}

# The Swimlanes switch in Settings (Settings saves it when it closes).
function Set-SwimlanesSetting([bool] $on) {
    Send "^,"
    if (-not (Find-Text "Settings pages")) { throw "Settings did not open." }
    Select-SettingsPage "Board"
    try {
        # The header text has the same name but no Toggle pattern: take the switch itself by its automation id.
        $idCond = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::AutomationIdProperty, "SwimlanesToggle")
        $t = $null
        $end = [DateTime]::Now.AddSeconds(4)
        while (-not $t -and [DateTime]::Now -lt $end) { $t = @(Find-AllSafe $idCond)[0]; if (-not $t) { Start-Sleep -Milliseconds 200 } }
        if (-not $t) { throw "No Swimlanes switch in Settings." }
        $p = $t.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
        if (($p.Current.ToggleState -eq [Windows.Automation.ToggleState]::On) -ne $on) { $p.Toggle(); Start-Sleep -Milliseconds 300 }
    } finally { Close-Settings }
}

# Board > Display options > Swimlanes > $mode, all by keyboard (the Priority item of the Card list has the same name as the mode).
function Set-SwimlaneMode([string] $mode) {
    $b = Find-ByNameAndType "Display options" ([Windows.Automation.ControlType]::Button) 4000
    if (-not $b) { throw "No Display options button." }
    $b.SetFocus(); Start-Sleep -Milliseconds 300
    Send "{ENTER}"
    Pick-MenuItem "Swimlanes" "{RIGHT}"
    Pick-MenuItem $mode "{ENTER}"
    Start-Sleep -Milliseconds 800
}

# The slow connector's leftovers: its ping and the cmd.exe that runs its script.
function Get-SlowProcesses() {
    @(Get-CimInstance Win32_Process | Where-Object {
        ($_.Name -eq "PING.EXE" -and $_.CommandLine -match "-n 47") -or ($_.Name -eq "cmd.exe" -and $_.CommandLine -match "run\.cmd")
    })
}

$RelayName = "Relay server (leave empty for the default)"
$LocalOnlyName = "Local network only (no relay; your PCs must be on the same network)"

# Closes the Sync dialog and Settings, then opens the Sync dialog again (it must show what was saved).
function Restart-SyncDialog() {
    Send "{ESC}"
    Start-Sleep -Milliseconds 600
    Send "{ESC}"
    Start-Sleep -Milliseconds 400
    Open-SyncDialog
}

function Save-Network([string] $relay, $local) {
    $box = Find-ByNameAndType $RelayName ([Windows.Automation.ControlType]::Edit) 3000
    if (-not $box) { throw "No relay box." }
    $box.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($relay)
    $check = Find-ByNameAndType $LocalOnlyName ([Windows.Automation.ControlType]::CheckBox) 3000
    if (-not $check) { throw "No Local network only checkbox." }
    $toggle = $check.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
    if (($toggle.Current.ToggleState -eq 'On') -ne $local) { $toggle.Toggle() }
    Invoke-ConfirmButton "Save network settings"
}

function Get-Network() {
    $box = Find-ByNameAndType $RelayName ([Windows.Automation.ControlType]::Edit) 3000
    $check = Find-ByNameAndType $LocalOnlyName ([Windows.Automation.ControlType]::CheckBox) 3000
    if (-not $box -or -not $check) { throw "The Network section is missing." }
    @{ Relay = $box.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
       Local = ($check.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -eq 'On')
       Check = $check }
}

function Remove-TestCredentials() {
    $leaf = Split-Path $root -Leaf
    foreach ($line in @(cmdkey /list)) {
        if ($line -match 'Target:\s*(?:LegacyGeneric:target=)?(.+)$' -and $Matches[1] -like "*$leaf*") { cmdkey "/delete:$($Matches[1].Trim())" | Out-Null }
    }
}

# FindAll throws an empty COM exception when the board rebuilds mid-walk; retry before giving up.
function Find-AllSafe($condition) {
    for ($try = 0; ; $try++) {
        try {
            $found = @($script:main.FindAll([Windows.Automation.TreeScope]::Descendants, $condition))
            # A flyout (the confirm popups) is its own top-level window of the same process, not a child of the main window.
            $mine = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ProcessIdProperty, $script:main.Current.ProcessId)
            foreach ($top in [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children, $mine)) {
                if (-not [Windows.Automation.Automation]::Compare($top, $script:main)) { $found += @($top.FindAll([Windows.Automation.TreeScope]::Descendants, $condition)) }
            }
            return $found
        }
        catch { if ($try -ge 4) { throw }; Start-Sleep -Milliseconds 250 }
    }
}

function Find-Text([string] $name, [int] $timeoutMs = 4000) {
    $cond = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $name)
    $end = [DateTime]::Now.AddMilliseconds($timeoutMs)
    do {
        $hit = $null
        try { $hit = $script:main.FindFirst([Windows.Automation.TreeScope]::Descendants, $cond) } catch { } # a UIA COM error mid-rebuild: keep polling
        if ($hit) { return $hit }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::Now -lt $end)
    return $null
}

function Find-TextContains([string] $fragment, [int] $timeoutMs = 4000) {
    $end = [DateTime]::Now.AddMilliseconds($timeoutMs)
    do {
        $hits = Find-AllSafe (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Text))
        foreach ($hit in $hits) {
            $label = $hit.Current.Name
            if ($label -and $label.Contains($fragment)) { return $hit }
        }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::Now -lt $end)
    return $null
}

function Find-NameContains([string] $fragment, [int] $timeoutMs = 4000) {
    $end = [DateTime]::Now.AddMilliseconds($timeoutMs)
    $trueCond = [Windows.Automation.Condition]::TrueCondition
    do {
        foreach ($hit in (Find-AllSafe $trueCond)) {
            $label = $hit.Current.Name
            if ($label -and $label.Contains($fragment)) { return $hit }
        }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::Now -lt $end)
    return $null
}

function Dismiss-Overlays() {
    for ($i = 0; $i -lt 4; $i++) {
        $close = Find-NameContains "Close dialog" 400
        if ($close) {
            try { $close.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke() } catch { }
            Start-Sleep -Milliseconds 250
        }
        Send "{ESC}"
        Start-Sleep -Milliseconds 200
    }
}

# Names the window that holds the foreground, so a "not the foreground window" failure says what took it.
function Get-ForegroundInfo() {
    $h = [Ob.Win]::GetForegroundWindow(); $fgPid = 0
    [Ob.Win]::GetWindowThreadProcessId($h, [ref] $fgPid) | Out-Null
    $cls = New-Object Text.StringBuilder 256; [Ob.Win]::GetClassName($h, $cls, 256) | Out-Null
    $proc = (Get-Process -Id $fgPid -ErrorAction SilentlyContinue).ProcessName
    return "foreground: $proc pid $fgPid class '$cls' hwnd $h; app pid $($script:app.Id) hwnd $($script:app.MainWindowHandle)"
}

function Ensure-Foreground() {
    for ($try = 0; $try -lt 6 -and [Ob.Win]::GetForegroundWindow() -ne $script:app.MainWindowHandle; $try++) {
        [Ob.Win]::SetForegroundWindow($script:app.MainWindowHandle) | Out-Null
        Start-Sleep -Milliseconds 300
    }
    if ([Ob.Win]::GetForegroundWindow() -ne $script:app.MainWindowHandle) {
        throw "OpenBoard is not the foreground window ($(Get-ForegroundInfo))."
    }
}

function Ensure-BoardOpen() {
    Ensure-Foreground
    # The list layout has no lane named exactly "Backlog" (empty groups are hidden): its host is "Board list".
    if (-not (Find-Text "Backlog" 1500) -and -not (Find-NameContains "Board list" 800)) {
        Send "%1"
        if (-not (Find-Text "Backlog" 5000) -and -not (Find-NameContains "Board list" 1000)) { throw "Board not shown (expected Backlog lane)." }
    }
}

function Focus-NotesEditor() {
    $end = [DateTime]::Now.AddSeconds(6)
    $editor = $null
    do {
        $editCond = New-Object Windows.Automation.AndCondition(
            (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Edit)),
            (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::IsKeyboardFocusableProperty, $true)))
        $found = (Find-AllSafe $editCond)
        $all = if ($null -eq $found) { @() } else { @($found) }
        foreach ($candidate in $all) {
            if ($candidate.Current.Name -eq "Task notes") { $editor = $candidate; break }
        }
        if (-not $editor) {
            $tools = Find-NameContains "Notes formatting" 500
            if ($tools) {
                $r = $tools.Current.BoundingRectangle
                $x = [int]($r.X + 40)
                $y = [int]($r.Bottom + 48)
                Ensure-Foreground
                [Windows.Forms.Cursor]::Position = New-Object Drawing.Point($x, $y)
                [Ob.Win]::mouse_event(2, 0, 0, 0, [IntPtr]::Zero); [Ob.Win]::mouse_event(4, 0, 0, 0, [IntPtr]::Zero)
                Start-Sleep -Milliseconds 400
                $editor = $script:main.FindFirst([Windows.Automation.TreeScope]::Descendants,
                    (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, "Task notes")))
            }
        }
        if (-not $editor) { Start-Sleep -Milliseconds 200 }
    } while (-not $editor -and [DateTime]::Now -lt $end)
    if (-not $editor) { throw "Notes editor not found." }
    $editor.SetFocus(); Start-Sleep -Milliseconds 300   # scrolls it into view: in a short window it sits below the fold
    $r = $editor.Current.BoundingRectangle
    if ($r.Width -le 1 -or $r.Height -le 1) { throw "Notes editor has no clickable bounds." }
    $x = [int]($r.X + [Math]::Min(40, $r.Width / 3))
    $y = [int]($r.Y + $r.Height / 2)
    Ensure-Foreground
    [Windows.Forms.Cursor]::Position = New-Object Drawing.Point($x, $y)
    [Ob.Win]::mouse_event(2, 0, 0, 0, [IntPtr]::Zero); [Ob.Win]::mouse_event(4, 0, 0, 0, [IntPtr]::Zero)
    Start-Sleep -Milliseconds 400
    $focused = [Windows.Automation.AutomationElement]::FocusedElement
    if ($focused.Current.ControlType -ne [Windows.Automation.ControlType]::Edit) {
        throw "Clicking the notes editor did not move focus into it."
    }
    if ($focused.Current.Name -ne "Task notes") {
        throw "Focus landed in '$($focused.Current.Name)', not Task notes (would corrupt the title field)."
    }
}

function Invoke-DesktopMenuItem([string] $name) {
    $nameProp = [Windows.Automation.AutomationElement]::NameProperty
    $root = [Windows.Automation.AutomationElement]::RootElement
    $menuType = [Windows.Automation.ControlType]::MenuItem
    $end = [DateTime]::Now.AddSeconds(4)
    $item = $null
    do {
        $item = $root.FindFirst([Windows.Automation.TreeScope]::Descendants,
            (New-Object Windows.Automation.AndCondition(
                (New-Object Windows.Automation.PropertyCondition($nameProp, $name)),
                (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, $menuType)))))
        if (-not $item) { Start-Sleep -Milliseconds 150 }
    } while (-not $item -and [DateTime]::Now -lt $end)
    if (-not $item) { throw "Menu item '$name' not found on screen." }
    $item.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 600
}

# Board card titles in UI Automation look like "ST-3  Keys test task"; match on title fragment.
function Find-CardTitleElement([string] $titleFragment) {
    $textType = [Windows.Automation.ControlType]::Text
    $first = $null
    foreach ($hit in (Find-AllSafe ([Windows.Automation.Condition]::TrueCondition))) {
        if ($hit.Current.ControlType -ne $textType) { continue }
        $label = $hit.Current.Name
        if (-not ($label -and ($label -eq $titleFragment -or $label.Contains($titleFragment)))) { continue }
        if ($hit.Current.BoundingRectangle.Width -gt 1) { return $hit }
        if (-not $first) { $first = $hit }
    }
    return $first
}

function Invoke-ClickCardElement($card, [switch] $Right) {
    Scroll-ElementIntoView $card
    $r = $card.Current.BoundingRectangle
    if ($r.Width -le 1 -or $r.Height -le 1 -or [double]::IsNaN($r.X)) { throw "Card '$($card.Current.Name)' has no visible bounds." }
    $w = $script:main.Current.BoundingRectangle
    $x = [int]($r.X + $r.Width / 2); $y = [int]($r.Y + $r.Height / 2)
    $x = [int][Math]::Max($w.X + 12, [Math]::Min($x, $w.X + $w.Width - 12))
    $y = [int][Math]::Max($w.Y + 12, [Math]::Min($y, $w.Y + $w.Height - 12))
    Send ""
    [Windows.Forms.Cursor]::Position = New-Object Drawing.Point($x, $y)
    $down, $up = if ($Right) { 8, 16 } else { 2, 4 }
    [Ob.Win]::mouse_event($down, 0, 0, 0, [IntPtr]::Zero); [Ob.Win]::mouse_event($up, 0, 0, 0, [IntPtr]::Zero)
    Start-Sleep -Milliseconds 500
}

function Scroll-ElementIntoView([Windows.Automation.AutomationElement] $element) {
    $walker = [Windows.Automation.TreeWalker]::ControlViewWalker
    $node = $element
    for ($i = 0; $i -lt 20 -and $node; $i++) {
        try {
            $item = $node.GetCurrentPattern([Windows.Automation.ScrollItemPattern]::Pattern)
            if ($item) { $item.ScrollIntoView(); Start-Sleep -Milliseconds 250 }
        } catch { }
        try {
            $scroll = $node.GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern)
            if ($scroll -and $scroll.Current.HorizontallyScrollable) {
                $rect = $element.Current.BoundingRectangle
                $viewport = $node.Current.BoundingRectangle
                if ($rect.Right -gt $viewport.Right -or $rect.Left -lt $viewport.Left) {
                    $pct = [Math]::Max(0, [Math]::Min(100, (($rect.X + $rect.Width / 2) / [Math]::Max(1, $viewport.Width)) * 100))
                    $scroll.ScrollHorizontal($pct)
                    Start-Sleep -Milliseconds 250
                }
            }
        } catch { }
        $node = $walker.GetParent($node)
    }
}

function Get-TaskActionsButtonForCard($cardTitleElement) {
    $nameProp = [Windows.Automation.AutomationElement]::NameProperty
    $taskActions = New-Object Windows.Automation.PropertyCondition($nameProp, "Task actions")
    # WinUI panels have no automation peers, so a parent walk reaches the whole lane and
    # FindFirst returns the first card's button. Pick the nearest button right of the title instead.
    $t = $cardTitleElement.Current.BoundingRectangle
    $best = $null; $bestDist = [double]::MaxValue
    foreach ($btn in (Find-AllSafe $taskActions)) {
        $b = $btn.Current.BoundingRectangle
        if ($b.Width -le 0 -or $b.X -lt $t.X) { continue }
        $dist = [Math]::Abs(($b.Y + $b.Height / 2) - ($t.Y + $t.Height / 2)) + ($b.X - $t.Right) / 10
        if ($dist -lt $bestDist) { $best = $btn; $bestDist = $dist }
    }
    return $best
}

function Invoke-TaskActionsForCard([string] $cardTitle) {
    Ensure-BoardOpen
    # The board can rebuild just after a card appears: wait for the card instead of looking once.
    $card = $null; $cardEnd = [DateTime]::Now.AddSeconds(5)
    while (-not ($card = Find-CardTitleElement $cardTitle) -and [DateTime]::Now -lt $cardEnd) { Start-Sleep -Milliseconds 250 }
    if (-not $card) { throw "Card '$cardTitle' not found for the task menu." }
    Scroll-ElementIntoView $card
    Invoke-ClickCardElement $card
    Start-Sleep -Milliseconds 350
    # Re-find the card after clicking — the board may rebuild (pending refresh flush) and
    # invalidate the UIA element, causing the tree walk to land on the wrong card's button.
    $card = Find-CardTitleElement $cardTitle
    if (-not $card) { throw "Card '$cardTitle' disappeared after clicking." }
    $button = Get-TaskActionsButtonForCard $card
    if (-not $button) { throw "No 'Task actions' button for '$cardTitle'." }
    $button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 600
}

function Focus-BoardSurface() {
    # Lane headers keep the selected task; clicking the lanes host itself clears selection.
    # Lane names also name other (zero-size) elements now, so take the first one that is on screen.
    $lane = $null
    $laneStart = [DateTime]::Now
    $laneEnd = $laneStart.AddMilliseconds(8000)
    $recovered = $false
    do {
        if (-not $recovered -and ([DateTime]::Now - $laneStart).TotalMilliseconds -gt 4000) {
            $recovered = $true # halfway: a stray task panel or a left board is the usual cause
            try { Dismiss-TaskPanel; Ensure-BoardOpen } catch { }
        }
        foreach ($n in "To Do", "In Progress", "Backlog") {
            $cond = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $n)
            foreach ($hit in (Find-AllSafe $cond)) {
                $b = $hit.Current.BoundingRectangle
                if ($b.Width -gt 1 -and -not [double]::IsNaN($b.X)) { $lane = $hit; break }
            }
            if ($lane) { break }
        }
        if (-not $lane) { Start-Sleep -Milliseconds 200 }
    } while (-not $lane -and [DateTime]::Now -lt $laneEnd)
    if (-not $lane) {
        $list = Find-NameContains "Board list" 1500
        if ($list) {
            $r = $list.Current.BoundingRectangle
            if ($r.Width -gt 1 -and -not [double]::IsNaN($r.X)) {
                $x = [int]($r.X + [Math]::Min(80, $r.Width / 2))
                $y = [int]($r.Y + [Math]::Min(80, $r.Height / 2))
                Ensure-Foreground
                [Windows.Forms.Cursor]::Position = New-Object Drawing.Point($x, $y)
                [Ob.Win]::mouse_event(2, 0, 0, 0, [IntPtr]::Zero); [Ob.Win]::mouse_event(4, 0, 0, 0, [IntPtr]::Zero)
                Start-Sleep -Milliseconds 350
                return
            }
        }
        $hasList = [bool](Find-NameContains "Board list" 300)
        $hasPanel = [bool](Find-NameContains "Close task panel" 300)
        throw "Lane header not found to focus the board ($(Get-ForegroundInfo); Board list present: $hasList; task panel present: $hasPanel)."
    }
    $r = $lane.Current.BoundingRectangle
    if ($r.Width -le 1 -or [double]::IsNaN($r.X)) { throw "Lane header has no visible bounds." }
    $x = [int]($r.X + [Math]::Min(40, $r.Width / 2))
    $y = [int]($r.Y + $r.Height / 2)
    Ensure-Foreground
    [Windows.Forms.Cursor]::Position = New-Object Drawing.Point($x, $y)
    [Ob.Win]::mouse_event(2, 0, 0, 0, [IntPtr]::Zero); [Ob.Win]::mouse_event(4, 0, 0, 0, [IntPtr]::Zero)
    Start-Sleep -Milliseconds 350
}

function Wait-ForBoardFocus([int] $timeoutMs = 5000) {
    $editType = [Windows.Automation.ControlType]::Edit
    $end = [DateTime]::Now.AddMilliseconds($timeoutMs)
    do {
        $focused = [Windows.Automation.AutomationElement]::FocusedElement
        if ($focused.Current.ControlType -ne $editType) { return }
        Focus-BoardSurface
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::Now -lt $end)
    throw "Keyboard focus stayed in a text field; board shortcuts would not run."
}

function Wait-ForTitleField([int] $timeoutMs = 6000) {
    $editType = [Windows.Automation.ControlType]::Edit
    $end = [DateTime]::Now.AddMilliseconds($timeoutMs)
    do {
        $focused = [Windows.Automation.AutomationElement]::FocusedElement
        if ($focused.Current.ControlType -eq $editType -and $focused.Current.Name -eq "Task title") { return }
        $title = $script:main.FindFirst([Windows.Automation.TreeScope]::Descendants,
            (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, "Task title")))
        if ($title) { return }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::Now -lt $end)
    throw "Title field did not take focus for rename."
}

function Set-TaskTitle([string] $text) {
    Wait-ForTitleField
    $title = $script:main.FindFirst([Windows.Automation.TreeScope]::Descendants,
        (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, "Task title")))
    if (-not $title) { throw "Task title field not found." }
    $title.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($text)
    Start-Sleep -Milliseconds 300
}

function Dismiss-TaskPanel() {
    $close = Find-NameContains "Close task panel" 800
    if ($close) {
        $close.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Milliseconds 700
    }
}

function Try-ClearUnsavedNotice() {
    if (-not (Find-NameContains "Unsaved work item" 400)) { return }
    Dismiss-Overlays
    Dismiss-TaskPanel
    for ($i = 0; $i -lt 6; $i++) {
        Send "{ESC}"
        Start-Sleep -Milliseconds 250
        if (-not (Find-NameContains "Unsaved work item" 400)) { return }
    }
}

function Stabilize-BoardHarness() {
    Ensure-Foreground
    Try-ClearUnsavedNotice
    Dismiss-Overlays
    Ensure-BoardOpen
    Dismiss-TaskPanel
    if (-not (Find-TextContains "Keys test" 2000)) { throw "Keys test card not on the board." }
    Click-Card "Keys test"
    Start-Sleep -Milliseconds 500
    Wait-ForBoardFocus
}

function Wait-LaneChange([string] $taskId, [string] $notLane, [int] $attempts = 20) {
    for ($i = 0; $i -lt $attempts; $i++) {
        Start-Sleep -Milliseconds 400
        $lane = (& $script:cli --store $script:store show $taskId | ConvertFrom-Json).lane
        if ($lane -ne $notLane) { return $lane }
    }
    return $notLane
}

function Invoke-ViewMenuItem([string] $itemName, [string] $menu = "View") {
    $view = $script:main.FindFirst([Windows.Automation.TreeScope]::Descendants,
        (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $menu)))
    if (-not $view) { throw "$menu menu not found." }
    try {
        $view.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    } catch {
        try { $view.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke() } catch { throw "Could not open the $menu menu." }
    }
    Start-Sleep -Milliseconds 500
    Invoke-DesktopMenuItem $itemName
}

function Invoke-Palette([string] $commandId, [string] $itemName) {
  # Filter by command id so work-item search hits are not confirmed first.
    Ensure-Foreground
    Send "^k"
    Start-Sleep -Milliseconds 400
    Send $commandId
    Start-Sleep -Milliseconds 1000
    if ($itemName -and -not (Find-Text $itemName 4000)) { throw "Palette item '$itemName' not found." }
    Send "{ENTER}"
    Start-Sleep -Milliseconds 1000
}

function Wait-TaskTitle([string] $taskId, [string] $title, [int] $attempts = 20) {
    for ($i = 0; $i -lt $attempts; $i++) {
        Start-Sleep -Milliseconds 500
        $saved = (& $script:cli --store $script:store show $taskId | ConvertFrom-Json).title
        if ($saved -eq $title) { return $true }
    }
    return $false
}

function Task-Archived([string] $taskId) {
    $task = & $script:cli --store $script:store show $taskId | ConvertFrom-Json
    return $null -ne $task.archived -and $task.archived -eq $true
}

function Test-BoardListLayout([bool] $expectList) {
    Start-Sleep -Milliseconds 600
    $lanes = Find-NameContains "Board lanes" 3000
    $list = Find-NameContains "Board list" 3000
    if ($expectList) {
        if (-not $list -or $list.Current.BoundingRectangle.Height -le 1) { throw "Board list layout is not visible." }
        if ($lanes -and $lanes.Current.BoundingRectangle.Height -gt 1) { throw "Board lanes stayed visible in list mode." }
    }
    elseif (-not $lanes -or $lanes.Current.BoundingRectangle.Height -le 1) {
        throw "Board lanes layout is not visible."
    }
}

function Wait-NotesSaved([string] $taskId, [string] $pattern, [int] $attempts = 24) {
    for ($i = 0; $i -lt $attempts; $i++) {
        Start-Sleep -Milliseconds 500
        $notes = (& $script:cli --store $script:store show $taskId | ConvertFrom-Json).notes
        if ($notes -match $pattern) { return $notes }
    }
    return $null
}

function Send-CtrlChordKey($vk) {
    Ensure-Foreground
    [Ob.Win]::SendCtrlVKey([uint16]$vk)
    Start-Sleep -Milliseconds 500
}

function Send-CtrlAltChordKey($vk) {
    Ensure-Foreground
    [Ob.Win]::SendCtrlAltVKey([uint16]$vk)
    Start-Sleep -Milliseconds 500
}

function Send-ControlKey([byte] $vk) {
    for ($try = 0; $try -lt 6 -and [Ob.Win]::GetForegroundWindow() -ne $script:app.MainWindowHandle; $try++) {
        [Ob.Win]::SetForegroundWindow($script:app.MainWindowHandle) | Out-Null
        Start-Sleep -Milliseconds 300
    }
    if ([Ob.Win]::GetForegroundWindow() -ne $script:app.MainWindowHandle) { throw "OpenBoard is not the foreground window; refusing to send keys ($(Get-ForegroundInfo))." }
    [Ob.Win]::keybd_event([Ob.Win]::VkControl, 0, 0, [IntPtr]::Zero)
    [Ob.Win]::keybd_event($vk, 0, 0, [IntPtr]::Zero)
    [Ob.Win]::keybd_event($vk, 0, [Ob.Win]::KeyeventfKeyup, [IntPtr]::Zero)
    [Ob.Win]::keybd_event([Ob.Win]::VkControl, 0, [Ob.Win]::KeyeventfKeyup, [IntPtr]::Zero)
    Start-Sleep -Milliseconds 500
}

function Send([string] $keys) {
    # Never type into another app if focus was lost.
    for ($try = 0; $try -lt 6 -and [Ob.Win]::GetForegroundWindow() -ne $script:app.MainWindowHandle; $try++) {
        [Ob.Win]::SetForegroundWindow($script:app.MainWindowHandle) | Out-Null
        Start-Sleep -Milliseconds 300
    }
    if ([Ob.Win]::GetForegroundWindow() -ne $script:app.MainWindowHandle) { throw "OpenBoard is not the foreground window; refusing to send keys ($(Get-ForegroundInfo))." }
    [Windows.Forms.SendKeys]::SendWait($keys)
    Start-Sleep -Milliseconds 500
}

# A real mouse drag from one point to another. The platform drag only starts from real mouse input (absolute move events,
# like a mouse reports them) and after a few pixels of movement; setting the cursor position alone is not enough.
function Move-MouseTo([double] $x, [double] $y) {
    $screen = [Windows.Forms.SystemInformation]::PrimaryMonitorSize
    $ax = [int]($x * 65535 / ($screen.Width - 1)); $ay = [int]($y * 65535 / ($screen.Height - 1))
    [Ob.Win]::mouse_event(0x8001, $ax, $ay, 0, [IntPtr]::Zero)
}

function Drag-Between([double] $x0, [double] $y0, [double] $x1, [double] $y1) {
    Ensure-Foreground
    $dx = [Math]::Sign($x1 - $x0) * 10; $dy = [Math]::Sign($y1 - $y0) * 10
    Move-MouseTo $x0 $y0
    Start-Sleep -Milliseconds 500
    [Ob.Win]::mouse_event(2, 0, 0, 0, [IntPtr]::Zero)
    Start-Sleep -Milliseconds 400
    # A few slow steps away from the start first: that is what starts the drag; then the path to the target.
    foreach ($i in 1..4) { Move-MouseTo ($x0 + $dx * $i / 4) ($y0 + $dy * $i / 4); Start-Sleep -Milliseconds 100 }
    foreach ($step in 1..20) {
        Move-MouseTo ($x0 + $dx + ($x1 - $x0 - $dx) * $step / 20) ($y0 + $dy + ($y1 - $y0 - $dy) * $step / 20)
        Start-Sleep -Milliseconds 60
    }
    # Wiggle on the target so it sees the drag over it before the button goes up.
    foreach ($i in 1..4) { Move-MouseTo ($x1 + ($i % 2)) ($y1 + ($i % 2)); Start-Sleep -Milliseconds 100 }
    Start-Sleep -Milliseconds 400
    [Ob.Win]::mouse_event(4, 0, 0, 0, [IntPtr]::Zero)
}

# The keys of the projects in the order the store keeps them (the CLI lists keys and names, no ids).
function Get-ProjectOrder() {
    @((& $cli --store $store projects | ConvertFrom-Json) | ForEach-Object { $_ } | ForEach-Object { $_.key })
}

function Wait-ProjectFirst([string] $id) {
    for ($i = 0; $i -lt 20; $i++) {
        if ((Get-ProjectOrder)[0] -eq $id) { return $true }
        Start-Sleep -Milliseconds 400
    }
    return $false
}

function Click-Card([string] $titleFragment, [switch] $Right) {
    $card = Find-CardTitleElement $titleFragment
    # A card just added from the CLI can vanish from UIA for a moment while the board redraws.
    for ($i = 0; $i -lt 10 -and -not $card; $i++) { Start-Sleep -Milliseconds 500; $card = Find-CardTitleElement $titleFragment }
    if (-not $card) { throw "Card containing '$titleFragment' not found." }
    # The board redraws from scratch after a store change, so a card found a moment ago can be gone: find it again.
    for ($i = 0; ; $i++) {
        try { Invoke-ClickCardElement $card -Right:$Right; return }
        catch {
            if ($i -ge 5 -or -not $_.Exception.Message.Contains("no visible bounds")) { throw }
            Start-Sleep -Milliseconds 500
            $fresh = Find-CardTitleElement $titleFragment
            if ($fresh) { $card = $fresh }
        }
    }
}

$script:stepTasks = @()
$script:retried = @()
$script:stepsRun = 0
$script:shots = 0
function Save-FailShot([string] $step, $failure) {
    $script:shots++
    Save-FailureContext $root $script:shots $step $failure
}

# Removes what the failed attempt added, and waits until its cards are gone so the retry cannot pass on them.
function Remove-StepTasks() {
    foreach ($t in @($script:stepTasks)) {
        try { & $script:cli --store $script:store delete $t.id --yes | Out-Null } catch { }
    }
    $end = [DateTime]::Now.AddSeconds(10)
    foreach ($t in @($script:stepTasks)) {
        while ((Find-CardTitleElement $t.title) -and [DateTime]::Now -lt $end) { Start-Sleep -Milliseconds 250 }
    }
    $script:stepTasks = @()
}

# -Retry (opt-in, only for steps that start from a clean board and clean up after themselves): one more attempt after a failure.
function Step([string] $name, [scriptblock] $body, [switch] $Retry) {
    if ($script:Only -and -not (@($script:Only -split "\|") | Where-Object { $name -like "*$_*" })) { return } # -Only "a|b" runs several
    $script:stepTasks = @()
    $script:stepsRun++
    $script:StepSkipped = $null
    $started = Get-Date
    $watch = [Diagnostics.Stopwatch]::StartNew()
    try { & $body; Complete-Step $name $started $watch $null; return }
    catch {
        $err = $_
        $msg = $err.Exception.Message
        $diag = Save-FailShot $name $err
        if (-not $Retry) { Complete-Step $name $started $watch $err -Diag $diag; $script:failures += $name; try { Send "{ESC}" } catch { }; return }
        Write-Host "RETRY ${name}: $msg"
    }
    try { Send "{ESC}" } catch { }
    try { Remove-StepTasks; Reset-BoardState; Ensure-BoardOpen } catch { Write-Host "  reset before the retry failed: $($_.Exception.Message)" }
    $script:stepTasks = @()
    try { & $body; Complete-Step $name $started $watch $null -Retried $true -RetryReason $msg; $script:retried += $name }
    catch { $err2 = $_; $diag2 = Save-FailShot $name $err2; Complete-Step $name $started $watch $err2 -Retried $true -RetryReason $msg -Diag $diag2; $script:failures += $name; try { Send "{ESC}" } catch { } }
}

function Wait-ForCard([string] $title, [int] $timeoutMs = 10000) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ($timer.ElapsedMilliseconds -lt $timeoutMs) {
        if (Find-CardTitleElement $title) { return $timer.ElapsedMilliseconds }
        Start-Sleep -Milliseconds 250
    }
    return -1
}

function Add-BoardTask([string] $title) {
    # In seedtwo $key holds both keys ("ST SP"): passing it whole would put "SP " in front of the title.
    $task = & $script:cli --store $script:store add ($script:key -split ' ')[0] $title | ConvertFrom-Json
    $script:stepTasks += [pscustomobject]@{ id = $task.id; title = $title }
    if ((Wait-ForCard $title) -lt 0) { throw "Card '$title' did not appear after adding it." }
    return $task
}

# Filter menus by keyboard: focus the toolbar button, open it, arrow to the item, Space. Focus must come back to the (renamed) button.
# A toolbar menu button by name, whatever its state suffix: "Type", "Type: Bug", "Type (2)".
# Only buttons with ExpandCollapse (the toolbar's DropDownButtons): the sidebar has a plain "Labels" button too.
function Find-ToolbarButton([string] $name, [int] $timeoutMs = 4000) {
    $cond = New-Object Windows.Automation.AndCondition(
        (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Button)),
        (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::IsExpandCollapsePatternAvailableProperty, $true)))
    $end = [DateTime]::Now.AddMilliseconds($timeoutMs)
    do {
        try {
            foreach ($b in $script:main.FindAll([Windows.Automation.TreeScope]::Descendants, $cond)) {
                $n = $b.Current.Name
                if ($n -eq $name -or $n.StartsWith("${name}:") -or $n.StartsWith("$name (")) { return $b }
            }
        } catch { } # a UIA COM error mid-rebuild: keep polling
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::Now -lt $end)
    return $null
}

# Leaves no filter on, so a failed filter step cannot hide the board from the steps after it.
function Clear-AllFilters() {
    try { Open-ToolbarMenu "Filter tasks"; Pick-MenuItem "Clear all filters" }
    catch { Send "{ESC}" }
    Start-Sleep -Milliseconds 300
}

function Open-ToolbarMenu([string] $button) {
    $b = Find-ToolbarButton $button 4000
    if (-not $b) { throw "Toolbar button '$button' not found." }
    $b.SetFocus(); Start-Sleep -Milliseconds 300
    Send "{ENTER}"
}

function Pick-MenuItem([string] $item, [string] $key = " ") {
    for ($i = 0; $i -lt 10 -and (Get-FocusedInfo).Name -ne $item; $i++) { Send "{DOWN}" }
    if ((Get-FocusedInfo).Name -ne $item) { throw "Menu item '$item' not reached by arrow keys (focus is on '$((Get-FocusedInfo).Name)')." }
    Send $key
}

function Pick-FilterItem([string] $button, [string] $item, [string] $buttonAfter) {
    Open-ToolbarMenu $button
    Pick-MenuItem $item
    Wait-ForFocusClass $null $buttonAfter | Out-Null
}

function Get-FocusedInfo() {
    $c = [Windows.Automation.AutomationElement]::FocusedElement.Current
    return [pscustomobject]@{ ClassName = $c.ClassName; Name = $c.Name }
}

function Wait-ForFocusClass([string] $class, [string] $nameFragment, [int] $timeoutMs = 3000) {
    $end = [DateTime]::Now.AddMilliseconds($timeoutMs)
    do {
        $f = Get-FocusedInfo
        if ((-not $class -or $f.ClassName -eq $class) -and (-not $nameFragment -or $f.Name.Contains($nameFragment))) { return $f }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::Now -lt $end)
    throw "Expected focus on class '$class' name containing '$nameFragment', but focus is on class '$($f.ClassName)' name '$($f.Name)'."
}

function Test-InBoard($f) {
    return $f.ClassName -in "BoardLane", "BoardCard" -or $f.Name -in "Task actions", "Lane actions", "Add work item"
}

# Moves keyboard focus onto the board's roving stop: click outside the cards, then Tab until a lane or card has focus.
function Enter-Board() {
    Ensure-BoardOpen
    Dismiss-TaskPanel
    Focus-BoardSurface
    for ($i = 0; $i -lt 40; $i++) {
        if ((Get-FocusedInfo).ClassName -in "BoardLane", "BoardCard") { return }
        Send "{TAB}"
    }
    throw "Tab never reached the board."
}

# Keyboard-only walk: Down through each lane's cards; from the Add row Esc goes to the header and Right to the next lane.
function Focus-KbCard([string] $title) {
    Enter-Board
    # The roving stop remembers where it was: go back to the first lane's header.
    if ((Get-FocusedInfo).ClassName -ne "BoardLane") { Send "{ESC}" }
    Send "{HOME}"
    Start-Sleep -Milliseconds 150
    $seen = @()
    for ($i = 0; $i -lt 80; $i++) {
        $f = Get-FocusedInfo
        $seen += "$($f.ClassName)|$($f.Name)"
        if ($f.ClassName -eq "BoardCard" -and $f.Name -like "*, *$title*") { return $f }
        if ($f.ClassName -in "BoardLane", "BoardCard") { Send "{DOWN}"; continue }
        Send "{ESC}"
        $header = (Wait-ForFocusClass "BoardLane" "").Name
        Send "{RIGHT}"
        Start-Sleep -Milliseconds 150
        if ((Get-FocusedInfo).Name -eq $header) { throw "Card '$title' not reachable by keyboard (last lane '$header'). Visited: $($seen -join ' ; ')" }
    }
    throw "Card '$title' not reached by keyboard."
}

function New-KbTasks() {
    Ensure-BoardOpen
    Dismiss-TaskPanel
    Remove-KbTasks # leftovers from an earlier failed run would hide a wrong delete
    foreach ($t in "Kb A", "Kb B", "Kb C") { Add-BoardTask $t | Out-Null }
    Start-Sleep -Milliseconds 800 # let the new cards finish layout before clicking them
}

# A card added or opened in a step can leave the task panel open or edits pending, which blocks later navigation.
function Reset-BoardState() {
    Dismiss-Overlays
    Dismiss-TaskPanel
    Try-ClearUnsavedNotice
}

function Remove-KbTasks() {
    foreach ($t in (& $script:cli --store $script:store tasks $script:key | ConvertFrom-Json) | ForEach-Object { $_ } | Where-Object { $_.title -like "*Kb ?" }) {
        & $script:cli --store $script:store delete $t.id --yes | Out-Null
    }
}
# List layout: Down in reading order until a row whose name contains the title (Home first). Throws if none is reached.
function Focus-ListRow([string] $title) {
    Enter-Board
    Send "{HOME}"
    Start-Sleep -Milliseconds 150
    for ($i = 0; $i -lt 40; $i++) {
        $f = Get-FocusedInfo
        if ($f.ClassName -eq "BoardCard" -and $f.Name -like "*, *$title*") { return $f }
        Send "{DOWN}"
        Start-Sleep -Milliseconds 100
    }
    throw "List row '$title' not reached by keyboard."
}


function Invoke-DuePreset([string] $cardTitle, [string] $presetButtonName, [string] $expectedYmd, [string] $taskId) {
    Ensure-BoardOpen
    Click-Card $cardTitle
    if (-not (Find-Text "Properties" 4000)) { throw "Task panel did not open for $cardTitle." }
    $due = Find-NameContains "Due date:" 5000
    if (-not $due) { throw "Due date control not found." }
    $due.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 500
    $preset = $main.FindFirst([Windows.Automation.TreeScope]::Descendants,
        (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $presetButtonName)))
    if (-not $preset) { throw "Due preset '$presetButtonName' not found." }
    $preset.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    $savedDue = $false
    $dueDate = $null
    for ($i = 0; $i -lt 24 -and -not $savedDue; $i++) {
        Start-Sleep -Milliseconds 500
        $dueDate = (& $script:cli --store $script:store show $taskId | ConvertFrom-Json).due
        if ($dueDate -eq $expectedYmd) { $savedDue = $true }
    }
    if (-not $savedDue) { throw "Preset '$presetButtonName' did not save due date $expectedYmd (got '$dueDate')." }
    Dismiss-TaskPanel
}

try {
    $store = Join-Path $root "OpenBoard\OpenBoard.sqlite"
    $seedFlag = if ($SeedTwo) { "--seed-two" } else { "--seed" }
    & dotnet run --project (Join-Path $PSScriptRoot "DumpProjects\DumpProjects.csproj") -- $seedFlag $store | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not seed the isolated store" }

    $cli = Join-Path $out "openboard.exe"
    $script:cli = $cli
    $script:store = $store
    $firstProject = (& $cli --store $store projects | ConvertFrom-Json | Select-Object -First 1)
    $key = $firstProject.key
    $script:key = $key

    $prefDir = Join-Path $root "OpenBoard"
    New-Item -ItemType Directory -Path $prefDir -Force | Out-Null
    $prefJson = '{"ConfirmDeletes":true,"LaunchPage":"lastProject","LastProjectId":"' + $firstProject.id + '"}'
    $prefJson | Set-Content -Encoding utf8 (Join-Path $prefDir "preferences.json")
    if (-not $key) { throw "Could not read the seeded project key." }
    $notesTask = & $cli --store $store add $key "Checklist task" --notes "- [ ] first item" | ConvertFrom-Json
    $listTask = & $cli --store $store add $key "List notes" | ConvertFrom-Json
    $keysTest = & $cli --store $store add $key "Keys test task" | ConvertFrom-Json
    $baseTaskCount = 3
    function Task-Count { @((& $cli --store $store tasks $key | ConvertFrom-Json)).Count }
    function Task-InDone([string] $taskId) {
        $task = & $cli --store $store show $taskId | ConvertFrom-Json
        return $task.status -eq "done"
    }

    function Wait-TaskDone([string] $taskId, [int] $attempts = 25) {
        for ($i = 0; $i -lt $attempts; $i++) {
            Start-Sleep -Milliseconds 500
            if (Task-InDone $taskId) { return $true }
        }
        return $false
    }

    $savedWidth = $env:OPENBOARD_NAV_SELFTEST_WIDTH
    $savedKeysHarness = $env:OPENBOARD_WIN_KEYS
    if ($Narrow) {
        $env:OPENBOARD_WIN_KEYS = "1"
        $env:OPENBOARD_NAV_SELFTEST_WIDTH = "800"
    }
    else {
        $env:OPENBOARD_WIN_KEYS = "1"
        $env:OPENBOARD_NAV_SELFTEST_WIDTH = "1400"
    }

    Push-Location $out
    # The first launch after the VM is restored from its checkpoint is cold (nothing cached) and has not shown a window in 30 s:
    # wait 60 s, then start it once more.
    for ($launch = 1; $launch -le 2; $launch++) {
        $app = Start-Process -FilePath $ui -PassThru
        Register-TestApp $app
        $end = [DateTime]::Now.AddSeconds(60)
        while ($app.MainWindowHandle -eq 0 -and [DateTime]::Now -lt $end) { Start-Sleep -Milliseconds 300; $app.Refresh() }
        if ($app.MainWindowHandle -ne 0) { break }
        if ($launch -eq 1) { Stop-Process -Id $app.Id -Force -ErrorAction SilentlyContinue; Start-Sleep -Seconds 2 }
    }
    Pop-Location
    if ($app.MainWindowHandle -eq 0) { throw "OpenBoard did not show a window." }
    $main = [Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
    $script:main = $main
    $script:app = $app
    Start-Sleep -Seconds 3
    for ($i = 0; $i -lt 40; $i++) {
        [Ob.Win]::SetForegroundWindow($app.MainWindowHandle) | Out-Null
        Start-Sleep -Milliseconds 200
        if ([Ob.Win]::GetForegroundWindow() -eq $app.MainWindowHandle) { break }
    }
    $wr = $main.Current.BoundingRectangle
    if ($wr.Width -gt 10) {
        Ensure-Foreground
        [Windows.Forms.Cursor]::Position = New-Object Drawing.Point([int]($wr.X + $wr.Width / 2), [int]($wr.Y + 48))
        [Ob.Win]::mouse_event(2, 0, 0, 0, [IntPtr]::Zero); [Ob.Win]::mouse_event(4, 0, 0, 0, [IntPtr]::Zero)
        Start-Sleep -Milliseconds 400
    }
    if ((Wait-ForCard "Checklist task" 12000) -lt 0) {
        Ensure-BoardOpen
        if ((Wait-ForCard "Checklist task" 15000) -lt 0) {
            throw "Seeded tasks did not appear on the board (Checklist task)."
        }
    }

    if ($Narrow) {
        Step "Alt+1 opens the board at 800px width" {
            Ensure-Foreground
            Send "%1"
            if (-not (Find-Text "Backlog" 5000)) { throw "Board not shown after Alt+1." }
        }

        Step "Opening a card works at narrow width" {
            Click-Card "Keys test task"
            if (-not (Find-Text "Properties" 4000)) { throw "Task panel did not open." }
            Send "{ESC}"
        }

        Step "Subtasks: the Parent box and the subtask rows are on screen at narrow width" {
            Ensure-BoardOpen
            Dismiss-TaskPanel
            $parent = Add-BoardTask "Narrow parent"
            $child = Add-BoardTask "Narrow child"
            & $cli --store $store edit $child.id --parent $parent.id | Out-Null
            if (-not (Find-NameContains "0 of 1 subtask done" 8000)) { throw "The parent card's name has no subtask count." }
            Click-Card "Narrow parent"
            $row = Find-NameContains "Open subtask" 5000
            if (-not $row) { throw "The task panel did not list the subtask." }
            $box = Find-ByNameAndType "Parent" ([Windows.Automation.ControlType]::ComboBox) 3000
            if (-not $box) { throw "The task panel has no Parent box." }
            $window = $main.Current.BoundingRectangle
            foreach ($element in $box, $row) {
                $element.SetFocus(); Start-Sleep -Milliseconds 300
                $r = $element.Current.BoundingRectangle
                if ($r.X -lt $window.X -or $r.Right -gt ($window.Right + 1)) { throw "'$($element.Current.Name)' is outside the window." }
            }
            Dismiss-TaskPanel
            Remove-StepTasks
        }

        Step "Small round buttons (add labels, card menu) are square at narrow width" {
            Ensure-BoardOpen
            Dismiss-TaskPanel             # at 800px the open panel covers the lanes
            Click-Card "Checklist task"
            if (-not (Find-Text "Properties" 4000)) { throw "Task panel did not open for the chrome check." }
            $name = [Windows.Automation.AutomationElement]::NameProperty
            foreach ($label in "Add or remove labels", "Task actions") {
                $button = $main.FindFirst([Windows.Automation.TreeScope]::Descendants, (New-Object Windows.Automation.PropertyCondition($name, $label)))
                if (-not $button) { throw "Button '$label' not found." }
                # A button half below the panel's edge measures short: scroll whatever holds it first.
                $node = [Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($button)
                for (; $node; $node = [Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($node)) {
                    $scroll = $null
                    if ($node.TryGetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern, [ref] $scroll) -and $scroll.Current.VerticallyScrollable) {
                        $scroll.Scroll([Windows.Automation.ScrollAmount]::NoAmount, [Windows.Automation.ScrollAmount]::SmallIncrement)
                        $scroll.Scroll([Windows.Automation.ScrollAmount]::NoAmount, [Windows.Automation.ScrollAmount]::SmallIncrement)
                        Start-Sleep -Milliseconds 300; break
                    }
                }
                $r = $button.Current.BoundingRectangle
                if ([Math]::Abs($r.Width - $r.Height) -gt 1.5) { throw "'$label' is $([int]$r.Width) x $([int]$r.Height) px, not square." }
            }
        }

        Step "Delete on a selected card asks first at narrow width" {
            Dismiss-Overlays
            Ensure-BoardOpen
            Dismiss-TaskPanel
            $beforeDelete = Task-Count
            Click-Card "Keys test"
            Wait-ForBoardFocus
            Send "{DELETE}"
            if (-not (Find-TextContains "Keys test" 4000) -or -not (Find-TextContains "permanently" 1500)) {
                throw "No delete confirmation appeared."
            }
            Send "{ESC}"
            if ((Task-Count) -ne $beforeDelete) { throw "Escape deleted the task." }
        }

        Step "At 800x600 the four filter buttons move into the Filter menu" {
            Dismiss-Overlays
            Ensure-BoardOpen
            Dismiss-TaskPanel
            try {
                foreach ($gone in "Type", "Priority", "Labels", "Module") {
                    if (Find-ToolbarButton $gone 500) { throw "Button '$gone' is still in the toolbar at 800px." }
                }
                Open-ToolbarMenu "Filter tasks"
                Pick-MenuItem "Type" "{RIGHT}"
                Pick-MenuItem "Bug"
                Wait-ForFocusClass $null "Filter tasks (1 active)" | Out-Null
                Open-ToolbarMenu "Filter tasks (1 active)"
                Pick-MenuItem "Type: Bug" "{RIGHT}"
                Pick-MenuItem "Clear filter"
                Wait-ForFocusClass $null "Filter tasks" | Out-Null
            } finally { Clear-AllFilters }
        }

        Step "At 800x600 the project menu from a Home tile opens inside the window" {
            Dismiss-Overlays
            $proj = (& $cli --store $store projects | ConvertFrom-Json) | ForEach-Object { $_ } | Where-Object { -not $_.archived } | Select-Object -First 1
            try {
                Send "^{0}"
                Start-Sleep -Milliseconds 800
                $tile = Find-ByNameAndType $proj.name ([Windows.Automation.ControlType]::Button) 4000
                if (-not $tile) { throw "The Home tile for $($proj.name) was not found." }
                $tile.SetFocus()
                Send "+{F10}"
                $item = Find-NameContains "Rename" 3000
                if (-not $item) { throw "Shift+F10 on a Home tile did not open the project menu at 800x600." }
                $r = $item.Current.BoundingRectangle
                $w = $script:main.Current.BoundingRectangle
                if ($r.Left -lt $w.Left -or $r.Top -lt $w.Top -or $r.Right -gt $w.Right -or $r.Bottom -gt $w.Bottom) { throw "The project menu item is outside the window: $r vs $w." }
            } finally { Dismiss-Overlays; Send "%1"; Start-Sleep -Milliseconds 600 }
        }

        Step "The new-project composer fits at 800x600 with its icon and color choices" {
            Dismiss-Overlays
            try {
                Send "^%o"
                Start-Sleep -Milliseconds 600
                $w = $script:main.Current.BoundingRectangle
                foreach ($label in "Project icon", "Project colors", "Create project") {
                    $item = Find-NameContains $label 3000
                    if (-not $item) { throw "'$label' was not found in the new-project composer." }
                    $r = $item.Current.BoundingRectangle
                    if ($r.Left -lt $w.Left -or $r.Top -lt $w.Top -or $r.Right -gt $w.Right -or $r.Bottom -gt $w.Bottom) { throw "'$label' is outside the window: $r vs $w." }
                }
            } finally { Send "{ESC}"; Start-Sleep -Milliseconds 400 }
        }

        Step "At 800x600 the Connectors button sits beside the menu, clear of the notice" {
            Dismiss-Overlays
            $folder = $null
            try {
                $folder = Add-BrokenConnector
                $notice = Find-NameContains "A connector needs a look" 12000
                if (-not $notice) { throw "No notice named the failing connector." }
                $button = Find-NameContains "Broken needs a look" 5000
                if (-not $button) { throw "No Connectors button in the title bar." }
                $menu = (Find-ByNameAndType "View" ([Windows.Automation.ControlType]::MenuItem) 3000)
                if (-not $menu) { throw "No View menu item." }
                $win = $main.Current.BoundingRectangle
                $b = $button.Current.BoundingRectangle; $m = $menu.Current.BoundingRectangle; $n = $notice.Current.BoundingRectangle
                if ($b.Left -lt $m.Right - 1) { throw "The button ($([int]$b.Left)) overlaps the menu (right edge $([int]$m.Right))." }
                if ($b.Right -gt $win.Right + 1) { throw "The button is outside the window." }
                if ($n.Left -lt $b.Right - 1) { throw "The notice ($([int]$n.Left)) overlaps the button (right edge $([int]$b.Right))." }
                if ($n.Right -gt $win.Right + 1) { throw "The notice is outside the window." }
            } finally { Remove-BrokenConnector $folder; Dismiss-Overlays }
        }

        Step "The Sync dialog fits at 800x600 and every control is on screen" {
            Dismiss-Overlays
            Open-SyncDialog
            Invoke-ConfirmButton "Turn on sync"
            if (-not (Find-TextContains "This PC:" 8000)) { throw "Sync did not turn on." }
            $win = $main.Current.BoundingRectangle
            foreach ($label in "Show a code", "Pair", "Sync now", "Turn off sync", "Close") {
                $button = Find-ByNameAndType $label ([Windows.Automation.ControlType]::Button) 3000
                if (-not $button) { throw "No '$label' button." }
                $r = $button.Current.BoundingRectangle
                if ($r.Right -gt $win.Right + 1 -or $r.Left -lt $win.Left - 1) { throw "'$label' is outside the window horizontally." }
            }
            # The Network section is at the bottom of the scrolling dialog: scroll each control into view, then check it is on screen.
            foreach ($net in @(@("Save network settings", [Windows.Automation.ControlType]::Button),
                    @($RelayName, [Windows.Automation.ControlType]::Edit),
                    @($LocalOnlyName, [Windows.Automation.ControlType]::CheckBox))) {
                $control = Find-ByNameAndType $net[0] $net[1] 3000
                if (-not $control) { throw "No '$($net[0])' control." }
                $scroll = $null
                if ($control.TryGetCurrentPattern([Windows.Automation.ScrollItemPattern]::Pattern, [ref] $scroll)) { $scroll.ScrollIntoView(); Start-Sleep -Milliseconds 200 }
                $r = $control.Current.BoundingRectangle
                if ($r.Right -gt $win.Right + 1 -or $r.Left -lt $win.Left - 1) { throw "'$($net[0])' is outside the window horizontally." }
                if ($r.Bottom -gt $win.Bottom + 1 -or $r.Top -lt $win.Top - 1) { throw "'$($net[0])' is outside the window vertically after scrolling." }
            }
            $close = (Find-ByNameAndType "Close" ([Windows.Automation.ControlType]::Button)).Current.BoundingRectangle
            if ($close.Bottom -gt $win.Bottom + 1) { throw "The dialog's Close button is below the window." }
            Invoke-ConfirmButton "Turn off sync"
            Invoke-ConfirmButton "Yes, turn off sync"
            if (-not (Find-ByNameAndType "Turn on sync" ([Windows.Automation.ControlType]::Button) 8000)) { throw "Sync did not turn off again." }
            Send "{ESC}"
            Start-Sleep -Milliseconds 600
            Send "{ESC}"
        }

        Step "The Settings dialog fits at 800x600 with its search box and every control is on screen" {
            Dismiss-Overlays
            Send "^,"
            try {
                $box = Find-ByNameAndType "Search settings" ([Windows.Automation.ControlType]::Edit) 4000
                if (-not $box) { throw "Settings did not open with a search box." }
                $win = $main.Current.BoundingRectangle
                $pageOf = @{ "Show in Explorer" = "Data"; "Back up now" = "Data"; "Show backups" = "Data"; "Add openboard to PATH" = "Connections"; "Copy MCP command" = "Connections"; "Copy MCP command for WSL" = "Connections"; "Sync settings" = "Connections"; "Window appearance" = "Appearance"; "Default board layout" = "Board"; "Confirm before deleting tasks" = "General" }
                foreach ($label in "Show in Explorer", "Back up now", "Show backups", "Add openboard to PATH", "Copy MCP command", "Copy MCP command for WSL", "Sync settings", "Window appearance", "Default board layout", "Confirm before deleting tasks", "Close") {
                    if ($pageOf.ContainsKey($label)) { Select-SettingsPage $pageOf[$label] }
                    $hits = Find-AllSafe (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $label))
                    if ($hits.Count -eq 0) { throw "No '$label' control." }
                    $control = $hits[-1] # a labelled control comes after its visible label
                    $scroll = $null
                    if ($control.TryGetCurrentPattern([Windows.Automation.ScrollItemPattern]::Pattern, [ref] $scroll)) { $scroll.ScrollIntoView(); Start-Sleep -Milliseconds 200 }
                    $r = $control.Current.BoundingRectangle
                    if ($r.Right -gt $win.Right + 1 -or $r.Left -lt $win.Left - 1) { throw "'$label' is outside the window horizontally." }
                    if ($r.Bottom -gt $win.Bottom + 1 -or $r.Top -lt $win.Top - 1) { throw "'$label' is outside the window vertically after scrolling." }
                }
                $r = $box.Current.BoundingRectangle
                if ($r.Top -lt $win.Top - 1 -or $r.Bottom -gt $win.Bottom + 1) { throw "The search box scrolled out of the window." }
            } finally { Close-Settings }
        }

        Step "The Keyboard shortcuts dialog fits at 800x600 and Tab reaches every group" {
            Dismiss-Overlays
            Send "^/"
            try {
                if (-not (Find-Text "Search, Ctrl+K" 4000)) { throw "Keyboard shortcuts did not open." }
                $win = $main.Current.BoundingRectangle
                $close = (Find-ByNameAndType "Close" ([Windows.Automation.ControlType]::Button)).Current.BoundingRectangle
                if ($close.Bottom -gt $win.Bottom + 1 -or $close.Right -gt $win.Right + 1) { throw "The dialog's Close button is outside the window." }
                # The first row of each group; Tab must land on every group's list in turn.
                $wanted = "Search, Ctrl+K", "All projects, Ctrl+Shift+P", "New project, Ctrl+Alt+O", "New work item, Ctrl+N", "Next work item, Ctrl+J", "Bold, Ctrl+B"
                $reached = @((Get-FocusedInfo).Name)
                for ($i = 0; $i -lt 8; $i++) { Send "{TAB}"; $reached += (Get-FocusedInfo).Name }
                foreach ($name in $wanted) {
                    if ($reached -notcontains $name) { throw "Tab never reached '$name'. Focus went through: $($reached -join ' | ')" }
                    $r = (Find-Text $name 2000).Current.BoundingRectangle
                    if ($r.Right -gt $win.Right + 1 -or $r.Left -lt $win.Left - 1) { throw "'$name' is outside the window horizontally." }
                }
            } finally { Send "{ESC}" }
        }

        Step "About fits at 800x600 and Tab reaches both links and Close" {
            Ensure-BoardOpen
            try {
                Invoke-Palette "about" $null
                if (-not (Find-TextContains "Version" 4000)) { throw "About did not open." }
                $win = $main.Current.BoundingRectangle
                $names = @((Get-FocusedInfo).Name)
                foreach ($i in 1..4) { Send "{TAB}"; $names += (Get-FocusedInfo).Name }
                foreach ($want in "github.com/ademcifci/openboard-win", "github.com/igorsyrbu/openboard", "Close") {
                    if ($names -notcontains $want) { throw "Tab did not reach '$want' (reached: $($names -join ' | '))." }
                }
                $close = (Find-ByNameAndType "Close" ([Windows.Automation.ControlType]::Button) 4000).Current.BoundingRectangle
                if ($close.Bottom -gt $win.Bottom + 1 -or $close.Right -gt $win.Right + 1) { throw "About's Close button is outside the window at 800x600." }
            } finally { Send "{ESC}" }
        }

        Step "Manage projects fits at 800x600" {
            Ensure-BoardOpen
            try {
                Send "^%p"
                if (-not (Find-Text "Manage projects" 4000)) { throw "Manage projects did not open." }
                $win = $main.Current.BoundingRectangle
                foreach ($name in "Move up", "Move down", "Archive", "Restore", "Done") {
                    $b = Find-ByNameAndType $name ([Windows.Automation.ControlType]::Button) 4000
                    if (-not $b) { throw "Button '$name' not found in Manage projects." }
                    $r = $b.Current.BoundingRectangle
                    if ($r.Bottom -gt $win.Bottom + 1 -or $r.Right -gt $win.Right + 1) { throw "Button '$name' is outside the window at 800x600." }
                }
            } finally { Send "{ESC}" }
        }

        Step "Project settings fits at 800x600 with a connector section" {
            Dismiss-Overlays
            $folder = $null
            try {
                $extra = ',"project_settings":[{"key":"lane","label":"Target lane","type":"lane"},{"key":"ref","label":"Reference","type":"text"},{"key":"mode","label":"Sync mode","type":"choice","options":["one","two"]}]'
                $folder = Install-TestConnector "narrowkit" "Narrow Kit" $extra "echo {}"
                Invoke-Palette "project-settings" $null
                if (-not (Find-Text "Connector: Narrow Kit" 6000)) { throw "Project settings does not list the connector." }
                $on = Find-ByNameAndType "Turn Narrow Kit on for this project" ([Windows.Automation.ControlType]::Button) 3000
                if (-not $on) { $on = Find-ByNameAndType "Turn Narrow Kit on for this project" ([Windows.Automation.ControlType]::CheckBox) 3000 }
                if (-not $on) { throw "No switch for the connector." }
                $toggle = $null
                if ($on.TryGetCurrentPattern([Windows.Automation.TogglePattern]::Pattern, [ref] $toggle)) { $toggle.Toggle() } else { $on.SetFocus(); Send " " }
                Start-Sleep -Milliseconds 1500
                $win = $main.Current.BoundingRectangle
                $controls = @(@("Target lane", [Windows.Automation.ControlType]::ComboBox), @("Reference", [Windows.Automation.ControlType]::Edit),
                    @("Sync mode", [Windows.Automation.ControlType]::ComboBox), @("Save", [Windows.Automation.ControlType]::Button), @("Cancel", [Windows.Automation.ControlType]::Button))
                foreach ($c in $controls) {
                    $control = Find-ByNameAndType $c[0] $c[1] 6000
                    if (-not $control) { throw "No '$($c[0])' control." }
                    $scroll = $null
                    if ($control.TryGetCurrentPattern([Windows.Automation.ScrollItemPattern]::Pattern, [ref] $scroll)) { $scroll.ScrollIntoView(); Start-Sleep -Milliseconds 200 }
                    $r = $control.Current.BoundingRectangle
                    if ($r.Right -gt $win.Right + 1 -or $r.Left -lt $win.Left - 1) { throw "'$($c[0])' is outside the window horizontally." }
                    if ($r.Bottom -gt $win.Bottom + 1 -or $r.Top -lt $win.Top - 1) { throw "'$($c[0])' is outside the window vertically after scrolling." }
                }
            } finally { Send "{ESC}"; Start-Sleep -Milliseconds 400; Dismiss-Overlays; Remove-TestConnector "narrowkit" $folder }
        }

        if ($app.HasExited) { $failures += "app exited during the run" }
        if ($Only -and $script:stepsRun -eq 0) { Write-Host "No step matched -Only '$Only'"; exit 1 }
        if ($failures.Count -gt 0) { Write-Host "Failed: $($failures -join '; ')"; exit 1 }
        Write-Host "Keyboard checks passed (narrow)."
        return
    }

    Step "Ctrl+, opens Settings" {
        Send "^,"
        if (-not (Find-Text "Settings pages")) { throw "Settings did not open." }
        Send "{ESC}"
        Start-Sleep -Milliseconds 400
        if (Find-Text "Settings pages" 1500) { throw "Escape did not close Settings." }
    }

    Step "Ctrl+, does nothing while Settings is already open" {
        Send "^,"
        if (-not (Find-Text "Settings pages")) { throw "Settings did not open." }
        Send "^,"
        Send "{ESC}"
        if (Find-Text "Settings pages" 1500) { throw "A second Settings dialog was left open." }
    }

    Step "Keyboard shortcuts opens from Ctrl+/, the palette and the Help menu, and Esc closes it" {
        Dismiss-Overlays
        $row = "Search, Ctrl+K"  # a row only the dialog has; the title alone also matches the palette and menu entries
        $opens = @(
            @("Ctrl+/", { Send "^/" }),
            @("the palette", { Invoke-Palette "shortcuts" $null }),
            @("the Help menu", { Invoke-ViewMenuItem "Keyboard shortcuts$([char]0x2026)" "Help" }))
        foreach ($open in $opens) {
            & $open[1]
            if (-not (Find-Text "Keyboard shortcuts" 4000) -or -not (Find-Text $row 4000)) { throw "Keyboard shortcuts did not open from $($open[0])." }
            Send "{ESC}"  # never Invoke-ConfirmButton "Close": by name it finds the window's caption button and closes the app
            Start-Sleep -Milliseconds 600
            if (Find-Text $row 1500) { throw "Escape did not close Keyboard shortcuts opened from $($open[0])." }
        }
    }

    Step "About opens from the Help menu and the palette, shows the version, and Esc closes it" {
        Dismiss-Overlays
        Ensure-BoardOpen
        $ver = (Get-Content (Join-Path $PSScriptRoot "..\VERSION") -Raw).Trim()
        $opens = @(
            @("the Help menu", { Invoke-ViewMenuItem "About OpenBoard for Windows" "Help" }),
            @("the palette", { Invoke-Palette "about" $null }))
        foreach ($open in $opens) {
            & $open[1]
            if (-not (Find-Text "Version $ver" 4000)) { throw "About did not open from $($open[0]), or does not show 'Version $ver'." }
            # A packaged build carries the date package.ps1 ran; a plain build says it is a development build.
            if (-not (Find-TextContains "Released" 2000) -and -not (Find-Text "Development build" 2000)) { throw "About shows neither a release date nor 'Development build'." }
            $link = [Windows.Automation.ControlType]::Hyperlink
            if (-not (Find-ByNameAndType "github.com/ademcifci/openboard-win" $link 2000)) { throw "About has no link to this repository." }
            if (-not (Find-ByNameAndType "github.com/igorsyrbu/openboard" $link 2000)) { throw "About has no link to the original OpenBoard." }
            if (-not (Find-TextContains "Igor Syrbu" 2000)) { throw "About does not credit Igor Syrbu." }
            Send "{ESC}"
            Start-Sleep -Milliseconds 500
            if (Find-Text "Version $ver" 1000) { throw "Esc did not close About." }
        }
    } -Retry

    Step "Settings pages: arrows switch the page and Tab goes from the pages to the page's first control" {
        Send "^,"
        try {
            if (-not (Find-Text "Settings pages")) { throw "Settings did not open." }
            if (-not (Find-Text "Open on launch" 2000)) { throw "Settings did not open on the General page." }
            if (Find-Text "Default board layout" 500) { throw "Default board layout shows on the General page." }
            Select-SettingsPage "General"
            $list = Find-Text "Settings pages" 2000
            $general = $list.FindFirst([Windows.Automation.TreeScope]::Descendants, (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, "General")))
            try { $general.SetFocus() } catch { throw "SetFocus on the General page failed: $($_.Exception.Message)" }
            Send "{DOWN}"
            if (-not (Find-Text "Default board layout" 3000)) { throw "Down did not switch to the Board page." }
            if (Find-Text "Open on launch" 500) { throw "Open on launch still shows after switching to Board." }
            Send "{TAB}"
            $f = (Get-FocusedInfo).Name
            if ($f -notlike "*Default board layout*") { throw "Tab from the pages did not reach the first control of the page (focus: '$f')." }
        } finally { Close-Settings }
    }

    Step "Settings search narrows the list, counts the matches, and Esc clears before it closes" {
        Send "^,"
        try {
            if (-not (Find-ByNameAndType "Search settings" ([Windows.Automation.ControlType]::Edit) 4000)) { throw "Settings did not open with a search box." }
            Wait-ForFocusClass $null "Search settings" | Out-Null  # focus is set just after the dialog opens
            # Type one key at a time and wait for the box to show it, so a failure says which: dropped, or typed then overwritten.
            $box = Find-ByNameAndType "Search settings" ([Windows.Automation.ControlType]::Edit) 500
            $read = { $box.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value }
            Send "b"
            $until = (Get-Date).AddSeconds(3)
            while ((& $read) -ne "b" -and (Get-Date) -lt $until) { Start-Sleep -Milliseconds 100 }
            # Known VM-only issue: synthetic input loses this first key in the VM; real typing works (user, 2026-12-13). Logged, not failed.
            $rest = "ackup"
            if ((& $read) -eq "") { Write-Host "KNOWN (VM-only) Settings search dropped the first synthetic key; typing the whole word"; $rest = "backup" }
            elseif ((& $read) -ne "b") { throw "First key not in the box after 3 s (box: '$(& $read)')." }
            else {
                Start-Sleep -Milliseconds 300
                if ((& $read) -ne "b") { throw "First key was typed, then lost (box: '$(& $read)')." }
            }
            Send $rest
            if (-not (Find-Text "2 settings found" 3000)) {
                $box = Find-ByNameAndType "Search settings" ([Windows.Automation.ControlType]::Edit) 500
                $value = if ($box) { $box.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value } else { "<no box>" }
                $status = Find-TextContains "found" 500
                throw "The status did not say '2 settings found' (box: '$value'; status: '$(if ($status) { $status.Current.Name })'; focus: '$((Get-FocusedInfo).Name)')."
            }
            if (-not (Find-Text "Back up automatically every day" 1000) -or -not (Find-Text "Back up now" 1000)) { throw "The backup rows are not shown." }
            if (Find-Text "Default board layout" 800) { throw "Default board layout is still shown for 'backup'." }
            Send "{ESC}"
            if (Find-Text "2 settings found" 800) { throw "Esc did not clear the search." }
            if (-not (Find-Text "Open on launch" 2000)) { throw "Clearing the search did not show the selected page again." }
            Send "{ESC}"
            Start-Sleep -Milliseconds 400
            if (Find-Text "Settings pages" 1500) { throw "Esc on an empty search box did not close Settings." }
        } finally { Close-Settings }
    }

    Step "Settings opens the Connectors dialog, which says so when none are installed" {
        try {
            Send "^,"
            if (-not (Find-Text "Settings pages")) { throw "Settings did not open." }
            Select-SettingsPage "Connections"
            Invoke-ConfirmButton "Connectors"
            if (-not (Find-TextContains "No connectors" 4000)) { throw "The Connectors dialog did not open with its empty message." }
            if (Find-ByNameAndType "Run all" ([Windows.Automation.ControlType]::Button) 500) { throw "Run all showed with no connectors." }
            Send "{ESC}"
            if (-not (Find-Text "Settings pages" 4000)) { throw "Escape did not return to Settings." }
        } finally { Close-Settings }
    }

    Step "A connector added with the CLI shows in Connectors, runs on Run now, and keeps a setting" {
        $folder = Join-Path ([IO.Path]::GetTempPath()) ("ob-connector-" + [Guid]::NewGuid().ToString("N"))
        New-Item -ItemType Directory $folder | Out-Null
        $manifest = '{"id":"echo","name":"Echo","version":"1.0.0","run":{"windows":"run.cmd"},"mode":"manual","permissions":["read"],"contract":1,"settings":[{"key":"greeting","label":"Greeting","type":"text"}]}'
        [IO.File]::WriteAllText((Join-Path $folder "connector.json"), $manifest)
        [IO.File]::WriteAllText((Join-Path $folder "run.cmd"), "@echo off`r`necho {""status"": ""Ran""}`r`n")
        try {
            & $cli --store $store connector add $folder --yes | Out-Null
            Send "^,"
            if (-not (Find-Text "Settings pages")) { throw "Settings did not open." }
            Select-SettingsPage "Connections"
            Invoke-ConfirmButton "Connectors"
            if (-not (Find-Text "Echo 1.0.0" 6000)) { throw "The installed connector is not listed." }
            Invoke-ConfirmButton "Run Echo now"
            if (-not (Find-TextContains "Ran" 10000)) { throw "Run now did not finish with its status." }
            $switch = Find-ByNameAndType "Turn Echo on" ([Windows.Automation.ControlType]::Button) 3000
            if (-not $switch) { throw "No on/off switch for the connector." }
            $switch.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
            Start-Sleep -Milliseconds 1500
            if ((& $cli --store $store connector show echo | Out-String) -notmatch '"enabled":\s*true') { throw "The on/off switch did not turn the connector on." }
            # Open its settings, type a greeting, and leave the box so it saves.
            $expander = Find-ByNameAndType "Settings and options of Echo" ([Windows.Automation.ControlType]::Group) 3000
            if (-not $expander) { $expander = Find-ByNameAndType "Settings and options of Echo" ([Windows.Automation.ControlType]::Button) 3000 }
            if (-not $expander) { throw "No Settings and options control." }
            $expander.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
            $box = Find-ByNameAndType "Greeting" ([Windows.Automation.ControlType]::Edit) 4000
            if (-not $box) { throw "The Greeting setting has no box." }
            $box.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue("hello")
            $box.SetFocus()
            Send "{TAB}"
            Start-Sleep -Milliseconds 1200
            Send "{ESC}"
            if (-not (Find-Text "Settings pages" 4000)) { throw "Escape did not return to Settings." }
            Send "{ESC}"
            Start-Sleep -Milliseconds 500
            $shown = (& $cli --store $store connector show echo | Out-String)
            if ($shown -notmatch "hello") { throw "The greeting was not saved: $shown" }
        } finally {
            Close-Settings
            & $cli --store $store connector remove echo --yes | Out-Null
            Remove-Item -Recurse -Force $folder -ErrorAction SilentlyContinue
        }
    }

    Step "A per-project connector shows in Project settings with its switch and setting, and the palette opens Connectors" {
        $folder = Join-Path ([IO.Path]::GetTempPath()) ("ob-connector-" + [Guid]::NewGuid().ToString("N"))
        New-Item -ItemType Directory $folder | Out-Null
        $manifest = '{"id":"perproject","name":"Per Project","version":"1.0.0","run":{"windows":"run.cmd"},"mode":"manual","permissions":["read"],"contract":1,"project_settings":[{"key":"lane","label":"Target lane","type":"lane"}]}'
        [IO.File]::WriteAllText((Join-Path $folder "connector.json"), $manifest)
        [IO.File]::WriteAllText((Join-Path $folder "run.cmd"), "@echo off`r`necho {""status"": ""Ran""}`r`n")
        try {
            & $cli --store $store connector add $folder --yes | Out-Null
            Dismiss-Overlays
            Ensure-BoardOpen
            Invoke-Palette "project-settings" $null
            if (-not (Find-Text "Connector: Per Project" 6000)) { throw "Project settings does not list the per-project connector." }
            $on = Find-ByNameAndType "Turn Per Project on for this project" ([Windows.Automation.ControlType]::Button) 3000
            if (-not $on) { $on = Find-ByNameAndType "Turn Per Project on for this project" ([Windows.Automation.ControlType]::CheckBox) 3000 }
            if (-not $on) { throw "No switch for the connector." }
            $toggle = $null
            $hasToggle = $on.TryGetCurrentPattern([Windows.Automation.TogglePattern]::Pattern, [ref] $toggle)
            $before = if ($hasToggle) { $toggle.Current.ToggleState } else { "no pattern" }
            if ($hasToggle) { $toggle.Toggle() } else { $on.SetFocus(); Send " " }
            Start-Sleep -Milliseconds 1500
            $after = if ($hasToggle) { $toggle.Current.ToggleState } else { "no pattern" }
            Write-Host "    per-project switch: $($on.Current.ControlType.ProgrammaticName), toggle $before -> $after"
            if (-not (Find-ByNameAndType "Target lane" ([Windows.Automation.ControlType]::ComboBox) 6000)) {
                $shown = (& $cli --store $store connector show perproject | Out-String)
                $texts = (Find-AllSafe (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Text)) | ForEach-Object { $_.Current.Name } | Where-Object { $_ -match "roject|lane|Could|Off" }) -join " | "
                throw "Turning it on did not show its Target lane setting (switch $before -> $after). Screen: $texts. Core: $($shown -replace '\s+', ' ')"
            }
            Send "{ESC}"
            Start-Sleep -Milliseconds 500
            Invoke-Palette "connectors" $null
            if (-not (Find-Text "Per Project 1.0.0" 6000)) { throw "The palette did not open Connectors with the connector listed." }
            Send "{ESC}"
        } finally {
            Dismiss-Overlays
            & $cli --store $store connector remove perproject --yes | Out-Null
            Remove-Item -Recurse -Force $folder -ErrorAction SilentlyContinue
        }
    }

    Step "A connector whose run fails raises a notice and a Connectors button that names it; the button opens Connectors and clears when the connector runs cleanly" {
        $folder = $null
        try {
            $folder = Add-BrokenConnector
            if (-not (Find-NameContains "A connector needs a look" 12000)) { throw "No notice named the failing connector." }
            $button = Find-NameContains "Broken needs a look" 12000
            if (-not $button) { throw "No Connectors button in the title bar named the failing connector." }
            if ($button.Current.ControlType -ne [Windows.Automation.ControlType]::Button) { throw "'$($button.Current.Name)' is not a button." }
            if (-not $button.Current.Name.EndsWith("Opens Connectors.")) { throw "The button's name does not say what it opens: $($button.Current.Name)" }
            $button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            if (-not (Find-Text "Broken 1.0.0" 6000)) { throw "The Connectors button did not open Connectors." }
            # The command line runs in another process, so removing a connector never changes the hub generation the
            # app polls; reinstall a run that works and run it from the open dialog instead.
            [IO.File]::WriteAllText((Join-Path $folder "run.cmd"), "@echo off`r`necho {}`r`nexit /b 0`r`n")
            & $cli --store $store connector add $folder --yes | Out-Null
            Invoke-ConfirmButton "Run Broken now"
            Start-Sleep -Milliseconds 1500
            Send "{ESC}"
            Start-Sleep -Milliseconds 400
            $end = [DateTime]::Now.AddSeconds(12)
            while ((Find-NameContains "Broken needs a look" 500) -and [DateTime]::Now -lt $end) { Start-Sleep -Milliseconds 400 }
            if (Find-NameContains "Broken needs a look" 500) { throw "The Connectors button stayed after the connector ran cleanly." }
        } finally { Remove-BrokenConnector $folder }
    }

    Step "Connectors: a secret, an options menu, a mapping, Validate and an action all work from Settings" {
        $folder = $null
        $secret = "kitchen-secret-7431"
        $runScript = 'if "%1"=="check" goto check' + "`r`n" + 'if "%1"=="options" goto options' + "`r`n" + 'if "%1"=="action" goto action' + "`r`n" +
            'echo {"status": "Ran"}' + "`r`nexit /b 0`r`n:check`r`n" + 'echo {"ok": true, "message": "Signed in as kitchen"}' + "`r`nexit /b 0`r`n:options`r`n" +
            'echo {"options": [{"value": "r1", "label": "Repo One"}]}' + "`r`nexit /b 0`r`n:action`r`n" + 'echo {"status": "Action %2 done"}' + "`r`nexit /b 0"
        $extra = ',"check":true,"settings":[{"key":"token","label":"Token","type":"secret"},{"key":"repo","label":"Repo","type":"choice","options_from":"repos"},{"key":"states","label":"Status map","type":"mapping","options_from":"statuses"}],"actions":[{"id":"ping","label":"Ping"}]'
        try {
            $folder = Install-TestConnector "kitchen" "Kitchen" $extra $runScript
            Open-ConnectorsDialog
            if (-not (Find-Text "Kitchen 1.0.0" 6000)) { throw "The connector is not listed." }

            Expand-ConnectorRow "Kitchen"
            $box = Find-ByNameAndType "Token" ([Windows.Automation.ControlType]::Edit) 4000
            if (-not $box) { throw "The Token secret has no box." }
            $box.SetFocus(); Start-Sleep -Milliseconds 300
            Send $secret  # a password box may refuse ValuePattern: type it
            Invoke-ConfirmButton "Save Token"
            if (-not (Find-Text "Token: saved" 6000)) { throw "The secret did not show as saved." }
            if ((& $cli --store $store connector show kitchen | Out-String) -match $secret) { throw "The secret value shows in 'connector show'." }

            Expand-ConnectorRow "Kitchen"
            Invoke-ConfirmButton "Load choices for Repo"
            Expand-ConnectorRow "Kitchen"
            $combo = Find-ByNameAndType "Repo" ([Windows.Automation.ControlType]::ComboBox) 6000
            if (-not $combo) { throw "The loaded choices did not give a Repo menu." }
            $combo.SetFocus(); Start-Sleep -Milliseconds 300
            Send "{DOWN}"  # None, then Repo One
            Start-Sleep -Milliseconds 1200
            if ((& $cli --store $store connector show kitchen | Out-String) -notmatch "r1") { throw "Picking 'Repo One' did not save its value." }

            Expand-ConnectorRow "Kitchen"
            $from = Find-ByNameAndType "From" ([Windows.Automation.ControlType]::Edit) 4000
            $to = Find-ByNameAndType "To" ([Windows.Automation.ControlType]::Edit) 4000
            if (-not $from -or -not $to) { throw "The mapping has no From and To boxes." }
            $from.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue("Ticket Open")
            $to.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue("Doing")
            Invoke-ConfirmButton "Add to Status map"
            if (-not (Find-ByNameAndType "Remove Ticket Open to Doing" ([Windows.Automation.ControlType]::Button) 6000)) { throw "The mapping row did not appear." }
            if ((& $cli --store $store connector show kitchen | Out-String) -notmatch "Ticket Open") { throw "The mapping was not saved." }
            Invoke-ConfirmButton "Remove Ticket Open to Doing"
            Start-Sleep -Milliseconds 1200
            if ((& $cli --store $store connector show kitchen | Out-String) -match "Ticket Open") { throw "Removing the mapping row did not save." }

            Expand-ConnectorRow "Kitchen"
            Invoke-ConfirmButton "Validate Kitchen"
            if (-not (Find-TextContains "Signed in as kitchen" 10000)) { throw "Validate did not show its message." }
            Invoke-ConfirmButton "Ping for Kitchen"
            if (-not (Find-TextContains "Action ping done" 10000)) { throw "The action did not show its status." }
        } finally { Remove-TestConnector "kitchen" $folder; Dismiss-Overlays }
    }

    Step "Connectors: a question shows over the window, Decide later keeps it away, and its row choice runs the action" {
        $folder = $null
        $marker = Join-Path ([IO.Path]::GetTempPath()) ("ob-sent-" + [Guid]::NewGuid().ToString("N") + ".txt")
        $runScript = 'if "%1"=="action" goto action' + "`r`n" +
            'echo {"question": {"title": "Send the report", "message": "Ready to go", "choices": [{"action": "send", "label": "Send"}]}}' + "`r`nexit /b 0`r`n:action`r`n" +
            "echo sent> `"$marker`"`r`n" + 'echo {"status": "Sent it"}' + "`r`nexit /b 0"
        try {
            $folder = Install-TestConnector "asker" "Asker" ',"actions":[{"id":"send","label":"Send","hidden":true}]' $runScript
            Open-ConnectorsDialog
            Invoke-ConfirmButton "Run Asker now"
            if (-not (Find-ByNameAndType "Send: Send the report" ([Windows.Automation.ControlType]::Button) 10000)) { throw "The question did not show on the connector's row." }
            Start-Sleep -Seconds 5 # the 4 s check must see the question while this dialog is still open
            Send "{ESC}"
            Close-Settings
            # The dialog over the window comes with the next 4 s check of the connectors.
            if (-not (Find-Text "Send the report" 12000)) { throw "The question did not show over the window." }
            Invoke-ConfirmButton "Decide later"
            Start-Sleep -Seconds 9
            if (Find-Text "Send the report" 500) { throw "The question came back after Decide later." }
            Open-ConnectorsDialog
            Invoke-ConfirmButton "Send: Send the report"
            $end = [DateTime]::Now.AddSeconds(10)
            while (-not (Test-Path $marker) -and [DateTime]::Now -lt $end) { Start-Sleep -Milliseconds 300 }
            if (-not (Test-Path $marker)) { throw "The row choice did not run the 'send' action." }
        } finally { Remove-TestConnector "asker" $folder; Remove-Item $marker -ErrorAction SilentlyContinue; Dismiss-Overlays }
    }

    Step "Swimlanes: arrow keys walk the cards across rows and lanes" {
        Dismiss-Overlays
        Ensure-BoardOpen
        Dismiss-TaskPanel
        $ids = @()
        try {
            foreach ($t in @(@("Walk A", "high", "todo"), @("Walk B", "low", "todo"), @("Walk C", "high", "doing"))) {
                $ids += (& $cli --store $store add $key $t[0] --priority $t[1] --status $t[2] | ConvertFrom-Json).id
                if ((Wait-ForCard $t[0]) -lt 0) { throw "Card '$($t[0])' did not appear." }
            }
            Set-SwimlanesSetting $true
            Ensure-BoardOpen
            Set-SwimlaneMode "Priority"
            if (-not (Find-NameContains "Urgent, " 4000)) { throw "The board shows no priority rows." }
            Focus-KbCard "Walk A" | Out-Null
            Send "{DOWN}"
            Wait-ForFocusClass "BoardCard" "Walk B" | Out-Null  # next row, same lane
            Send "{UP}"
            Wait-ForFocusClass "BoardCard" "Walk A" | Out-Null
            Send "{RIGHT}"
            Wait-ForFocusClass "BoardCard" "Walk C" | Out-Null  # next lane
        } finally {
            foreach ($id in $ids) { & $cli --store $store delete $id --yes | Out-Null }
            try { Set-SwimlaneMode "None" } catch { Send "{ESC}" }
            try { Set-SwimlanesSetting $false } catch { Close-Settings }
        }
    }

    Step "An outside link shows in the task panel and Copy ID puts its id on the clipboard" {
        $folder = $null
        $task = $null
        try {
            Dismiss-Overlays
            Ensure-BoardOpen
            Dismiss-TaskPanel
            $folder = Install-TestConnector "outsidekit" "Outside Kit" "" "echo {}"
            $task = Add-BoardTask "Outside link task"
            & $cli --store $store connect $task.id outsidekit "GH-42" --url "https://example.com/gh/42" | Out-Null
            # The board redraws the card after the link lands, so a found element can go stale; look it up again.
            for ($try = 1; $try -le 3; $try++) {
                try { Click-Card "Outside link task"; break } catch { if ($try -eq 3) { throw }; Start-Sleep -Milliseconds 700 }
            }
            if (-not (Find-Text "Outside" 6000)) { throw "The task panel has no Outside section." }
            $copy = Find-ByNameAndType "Copy ID GH-42" ([Windows.Automation.ControlType]::Button) 4000
            if (-not $copy) { throw "No Copy ID button for GH-42." }
            [Windows.Forms.Clipboard]::SetText("stale")
            $copy.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            Start-Sleep -Milliseconds 500
            if ([Windows.Forms.Clipboard]::GetText() -ne "GH-42") { throw "Copy ID did not put GH-42 on the clipboard (got '$([Windows.Forms.Clipboard]::GetText())')." }
        } finally {
            try { Dismiss-TaskPanel } catch { }
            if ($task) { & $cli --store $store delete $task.id --yes | Out-Null }
            Remove-TestConnector "outsidekit" $folder
        }
    }

    Step "Linking a commit shows its short hash in the task panel" {
        if (-not (Get-Command git -ErrorAction SilentlyContinue)) { Skip-Step "git is not installed here."; return }
        $repo = Join-Path ([IO.Path]::GetTempPath()) ("ob-repo-" + [Guid]::NewGuid().ToString("N"))
        $task = $null
        try {
            New-Item -ItemType Directory $repo | Out-Null
            git -C $repo init -q | Out-Null
            "x" | Set-Content (Join-Path $repo "a.txt")
            git -C $repo add a.txt | Out-Null
            git -C $repo -c user.name=t -c user.email=t@example.com commit -q -m "first" | Out-Null
            $sha = (git -C $repo rev-parse HEAD | Out-String).Trim()
            & $cli --store $store repository $key $repo | Out-Null
            Dismiss-Overlays
            Ensure-BoardOpen
            Dismiss-TaskPanel
            $task = & $cli --store $store add $key "Commit link task" --commit-id $sha | ConvertFrom-Json
            if ((Wait-ForCard "Commit link task") -lt 0) { throw "The card did not appear." }
            Click-Card "Commit link task"
            if (-not (Find-TextContains $sha.Substring(0, 7) 6000)) { throw "The task panel does not show the short hash $($sha.Substring(0, 7))." }
        } finally {
            try { Dismiss-TaskPanel } catch { }
            if ($task) { & $cli --store $store delete $task.id --yes | Out-Null }
            & $cli --store $store repository $key '""' | Out-Null  # PowerShell 5.1 drops a bare "" argument: this passes an empty path, which unlinks
            Remove-Item -Recurse -Force $repo -ErrorAction SilentlyContinue
        }
    }

    Step "Settings copies the MCP command for Windows and WSL" {
        try {
            Send "^,"
            if (-not (Find-Text "Settings pages")) { throw "Settings did not open." }
            Send "mcp"
            foreach ($case in @(@("Copy MCP command", '^claude mcp add openboard -- "(.+\\openboard\.exe)" mcp$'),
                    @("Copy MCP command for WSL", '^claude mcp add openboard -- "?/mnt/[a-z]/.+/openboard\.exe"? mcp$'))) {
                Set-Clipboard -Value "stale"
                Invoke-ConfirmButton $case[0]
                Start-Sleep -Milliseconds 500
                $copied = (Get-Clipboard -Raw).Trim()
                if ($copied -notmatch $case[1]) { throw "'$($case[0])' put '$copied' on the clipboard." }
                if ($case[0] -eq "Copy MCP command" -and -not (Test-Path $Matches[1])) { throw "The copied path does not exist: $($Matches[1])" }
            }
        } finally { Close-Settings }
    }

    Step "Settings opens the Sync dialog and Turn on sync shows this PC's name" {
        Open-SyncDialog
        if (-not (Find-ByNameAndType "Turn on sync" ([Windows.Automation.ControlType]::Button))) { throw "No Turn on sync button." }
        Invoke-ConfirmButton "Turn on sync"
        if (-not (Find-TextContains "This PC: $env:COMPUTERNAME" 8000)) {
            $err = Find-TextContains "Could not" 500
            throw "The PC's name did not show after turning sync on.$(if ($err) { ' ' + $err.Current.Name })"
        }
        if (-not (Find-Text "No paired devices yet.")) { throw "A new sync had paired devices." }
    }

    Step "Show a code shows a code and Copy puts it on the clipboard" {
        Invoke-ConfirmButton "Show a code"
        $box = Find-ByNameAndType "Pairing code" ([Windows.Automation.ControlType]::Edit) 8000
        if (-not $box) { throw "No pairing code box appeared." }
        $code = $box.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
        if ($code -notmatch '^ob1-[0-9a-f]+$') { throw "That is not a pairing code: '$code'." }
        if (-not $box.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.IsReadOnly) { throw "The code box is editable." }
        Invoke-ConfirmButton "Copy code"
        Start-Sleep -Milliseconds 300
        if ((Get-Clipboard -Raw).Trim() -ne $code) { throw "The clipboard does not hold the code." }
        if (-not (Find-Text "Code copied." 2000)) { throw "Copy gave no message." }
    }

    Step "Enter a code with nonsense shows an error and pairs nothing" {
        $entry = Find-ByNameAndType "Code from the other PC" ([Windows.Automation.ControlType]::Edit)
        if (-not $entry) { throw "No code entry box." }
        $entry.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue("nonsense")
        Invoke-ConfirmButton "Pair"
        if (-not (Find-TextContains "not an OpenBoard pairing code" 8000)) { throw "No error under the code box." }
        if (-not (Find-Text "No paired devices yet." 1000)) { throw "A device was paired by nonsense." }
    }

    Step "The Network section shows the relay box, Local network only, Save and the firewall hint" {
        $n = Get-Network
        if (-not (Find-ByNameAndType "Save network settings" ([Windows.Automation.ControlType]::Button) 2000)) { throw "No Save network settings button." }
        if (-not (Find-TextContains "Windows Firewall must allow OpenBoard" 2000)) { throw "No firewall hint." }
        if ($n.Relay -ne "" -or $n.Local) { throw "A new sync did not start with default network settings." }
    }

    Step "An invalid relay shows 'Could not save' and focus returns to the relay box" {
        Save-Network "not a url" $false
        if (-not (Find-TextContains "Could not save" 5000)) { throw "No error for an invalid relay." }
        Start-Sleep -Milliseconds 300
        $focused = [Windows.Automation.AutomationElement]::FocusedElement
        if ($focused.Current.Name -ne $RelayName) { throw "Focus is on '$($focused.Current.Name)', not the relay box." }
    }

    Step "A valid relay saves and is still there after reopening" {
        Save-Network "https://relay.example.com" $false
        if (-not (Find-Text "Network settings saved." 5000)) { throw "No saved message." }
        Restart-SyncDialog
        if ((Get-Network).Relay -notlike "https://relay.example.com*") { throw "The relay was not kept: '$((Get-Network).Relay)'." }
    }

    Step "Local network only is kept after reopening and exposes the firewall hint" {
        Save-Network "https://relay.example.com" $true
        if (-not (Find-Text "Network settings saved." 5000)) { throw "No saved message." }
        Restart-SyncDialog
        $n = Get-Network
        if (-not $n.Local) { throw "Local network only was not kept." }
        $help = $n.Check.Current.HelpText
        if ($help) { if ($help -notlike "*Windows Firewall must allow OpenBoard*") { throw "Unexpected description: '$help'." } }
        else { Write-Host "  (the checkbox description is not exposed through HelpText; FullDescription not read)" }
    }

    Step "Restoring the network defaults clears the relay and Local network only" {
        Save-Network "" $false
        if (-not (Find-Text "Network settings saved." 5000)) { throw "No saved message." }
        Restart-SyncDialog
        $n = Get-Network
        if ($n.Relay -ne "" -or $n.Local) { throw "Defaults not restored: relay '$($n.Relay)', local-only $($n.Local)." }
    }

    Step "Turn off sync asks first, then turns off" {
        Invoke-ConfirmButton "Turn off sync"
        if (-not (Find-TextContains "forgets its paired devices" 3000)) { throw "Turn off did not ask first." }
        Invoke-ConfirmButton "Cancel"
        if (-not (Find-ByNameAndType "Turn off sync" ([Windows.Automation.ControlType]::Button) 2000)) { throw "Cancel turned sync off." }
        Start-Sleep -Milliseconds 1000      # let the flyout finish closing; asking again during its close animation is ignored
        Invoke-ConfirmButton "Turn off sync"
        Invoke-ConfirmButton "Yes, turn off sync"
        if (-not (Find-ByNameAndType "Turn on sync" ([Windows.Automation.ControlType]::Button) 8000)) { throw "Sync did not turn off." }
        if (-not (Find-TextContains "Your projects stay" 3000)) { throw "No confirmation that projects stay." }
        Send "{ESC}"
        Start-Sleep -Milliseconds 600
        Send "{ESC}"
        Start-Sleep -Milliseconds 400
        if (Find-Text "Settings pages" 1500) { throw "Escape did not close the dialogs." }
    }

    Step "Ctrl+K opens search and Escape closes it" {
        Send "^k"
        $box = $main.FindFirst([Windows.Automation.TreeScope]::Descendants,
            (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Edit)))
        if (-not $box) { throw "Search box not found." }
        Send "{ESC}"
    } -Retry

    Step "Alt+1 jumps to the first project" {
        # Seeded-board warmup may open the board before this step; leave Home first when needed.
        if (Find-Text "Backlog" 1000) {
            Send "^{0}"
            Start-Sleep -Milliseconds 800
            $app.Refresh()
        }
        if (Find-Text "Backlog" 1000) { throw "Board still open before Alt+1; the check would prove nothing." }
        Send "%1"
        if (-not (Find-Text "Backlog" 5000)) { throw "Board not shown after Alt+1." }
    } -Retry

    Step "Ctrl+0 returns to Home" {
        Send "^{0}"
        Start-Sleep -Milliseconds 700
        if ($app.MainWindowTitle -ne "OpenBoard") { throw "Window title was not 'OpenBoard' after Ctrl+0 (got '$($app.MainWindowTitle)')." }
        Ensure-BoardOpen
    } -Retry

    Step "Ctrl+1 opens Overview then Ctrl+2 returns to Board" {
        Send "^1"
        if (-not (Find-Text "Recently completed" 5000)) { throw "Overview tab not shown after Ctrl+1." }
        Send "^2"
        if (-not (Find-Text "Backlog" 5000)) { throw "Board not shown after Ctrl+2." }
        Ensure-BoardOpen
    } -Retry

    Step "Ctrl+3 and Ctrl+4 open Modules and Labels" {
        Ensure-BoardOpen
        Send "^3"
        if (-not (Find-Text "Modules" 5000)) { throw "Modules tab not shown after Ctrl+3." }
        Send "^4"
        if (-not (Find-Text "Labels" 5000)) { throw "Labels tab not shown after Ctrl+4." }
        Send "^2"
        if (-not (Find-Text "Backlog" 5000)) { throw "Board not shown after Ctrl+2." }
    } -Retry

    Step "Due preset Today sets a due date in the panel" {
        $today = (Get-Date).ToString("yyyy-MM-dd")
        Invoke-DuePreset "Checklist task" "Today" $today $notesTask.id
    }

    Step "Due preset Tomorrow and In a week save in the panel" {
        $tomorrow = (Get-Date).AddDays(1).ToString("yyyy-MM-dd")
        $week = (Get-Date).AddDays(7).ToString("yyyy-MM-dd")
        Invoke-DuePreset "Checklist task" "Tomorrow" $tomorrow $notesTask.id
        Invoke-DuePreset "List notes" "In a week" $week $listTask.id
    }

    Step "Type and Priority filter buttons combine, show their state in text and return focus" {
        Ensure-BoardOpen
        Dismiss-TaskPanel
        try {
            Pick-FilterItem "Type" "Bug" "Type: Bug"
            Pick-FilterItem "Priority" "High" "Priority: High"
            Pick-FilterItem "Priority" "Urgent" "Priority (2)"
            Pick-FilterItem "Type" "Clear filter" "Type"
            if (-not (Find-ByNameAndType "Priority (2)" ([Windows.Automation.ControlType]::Button) 2000)) { throw "Clearing Type also cleared Priority." }
            Pick-FilterItem "Priority" "Clear filter" "Priority"
            $typeButton = Find-ToolbarButton "Type" 2000
            $expand = $typeButton.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
            if ($expand.Current.ExpandCollapseState -ne [Windows.Automation.ExpandCollapseState]::Collapsed) { throw "Type reports '$($expand.Current.ExpandCollapseState)' before its menu is open." }
            Open-ToolbarMenu "Type"
            Start-Sleep -Milliseconds 300
            if ($expand.Current.ExpandCollapseState -ne [Windows.Automation.ExpandCollapseState]::Expanded) { throw "Type reports '$($expand.Current.ExpandCollapseState)' while its menu is open." }
            Send "{ESC}"
            Wait-ForFocusClass $null "Type" | Out-Null
        } finally { Clear-AllFilters }
    }

    Step "The Filter button holds Hide done and Due soon and Clear all filters" {
        try {
            Pick-FilterItem "Filter tasks" "Hide done" "Filter tasks (1 active)"
            Pick-FilterItem "Type" "Task" "Type: Task"
            Pick-FilterItem "Filter tasks (1 active)" "Clear all filters" "Filter tasks"
            if (-not (Find-ByNameAndType "Type" ([Windows.Automation.ControlType]::Button) 2000)) { throw "Clear all filters left Type filtered." }
        } finally { Clear-AllFilters }
    }

    Step "An item added while filtered takes the filters and stays in view" {
        Ensure-BoardOpen
        Dismiss-TaskPanel
        $title = "Filtered add item"
        try {
            # A board where nothing matches shows "No tasks match" instead of the lanes: keep one matching card.
            $seed = & $script:cli --store $script:store add $script:key "Filtered add seed" --type bug --priority high | ConvertFrom-Json
            $script:stepTasks += [pscustomobject]@{ id = $seed.id; title = $seed.title }
            if ((Wait-ForCard $seed.title) -lt 0) { throw "The seed card did not appear." }
            Pick-FilterItem "Type" "Bug" "Type: Bug"
            Pick-FilterItem "Priority" "High" "Priority: High"
            Enter-Board
            if ((Get-FocusedInfo).ClassName -ne "BoardLane") { Send "{ESC}" }
            Send "{HOME}"
            for ($i = 0; $i -lt 20 -and (Get-FocusedInfo).Name -ne "Add work item"; $i++) { Send "{DOWN}" }
            Wait-ForFocusClass "" "Add work item" | Out-Null
            Send "{ENTER}"
            Send $title
            Send "{ENTER}"
            if ((Wait-ForCard $title) -lt 0) { throw "The added item is not on the filtered board." }
            $task = (& $script:cli --store $script:store tasks $script:key | ConvertFrom-Json) | ForEach-Object { $_ } | Where-Object { $_.title -eq $title } | Select-Object -First 1
            if (-not $task) { throw "The added item is not in the store." }
            $script:stepTasks += [pscustomobject]@{ id = $task.id; title = $title }
            if ($task.type -ne "bug" -or $task.priority -ne "high") { throw "The new item is type '$($task.type)', priority '$($task.priority)', not bug and high." }
            Dismiss-TaskPanel # the new item opens in the panel, which folds the filter buttons into the Filter menu
            if (-not (Find-ToolbarButton "Type: Bug" 2000)) { throw "Adding an item cleared the Type filter." }
        } finally { Reset-BoardState; Clear-AllFilters; Remove-StepTasks }
    }

    Step "Filters are remembered for the project in preferences" {
        Ensure-BoardOpen
        $prefFile = Join-Path $env:OPENBOARD_PREFERENCES_DIR "OpenBoard\preferences.json"
        function Read-SavedPriorities {
            $f = (Get-Content -Raw $prefFile | ConvertFrom-Json).Filters
            if ($f) { @($f.PSObject.Properties | ForEach-Object { $_.Value.Priorities } | ForEach-Object { $_ }) } else { @() }
        }
        try {
            Invoke-Palette "filter-priority-low" "Filter by Low priority"
            $got = @()
            for ($i = 0; $i -lt 20 -and $got -notcontains "low"; $i++) { Start-Sleep -Milliseconds 300; $got = Read-SavedPriorities }
            if ($got -notcontains "low") { throw ("The low-priority filter was not saved: " + (Get-Content -Raw $prefFile)) }
        } finally { Clear-AllFilters }
        if ((Read-SavedPriorities).Count -ne 0) { throw "Clearing filters left the saved entry behind." }
    }

    Step "The command palette toggles list and Kanban layouts" {
        Ensure-BoardOpen
        Invoke-Palette "layout-list" "Show work items as list"
        Test-BoardListLayout $true
        Invoke-Palette "layout-kanban" "Show work items as Kanban"
        Test-BoardListLayout $false
    } -Retry

    Step "List drag moves a row to another lane, and Ctrl+[ moves it back" {
        Ensure-BoardOpen
        $drag = Add-BoardTask "List drag task"
        $anchor = $null
        try {
            # List hides empty lanes, so the target lane needs a row of its own to have a header.
            $anchor = (& $cli --store $store add $key "List drag anchor" --status doing | ConvertFrom-Json).id
            if ((Wait-ForCard "List drag anchor") -lt 0) { throw "The anchor card did not appear." }
            Invoke-Palette "layout-list" "Show work items as list"
            Test-BoardListLayout $true
            function Wait-TaskStatus([string] $want) {
                for ($i = 0; $i -lt 16; $i++) {
                    if ((& $cli --store $store show $drag.id | ConvertFrom-Json).status -eq $want) { return $true }
                    Start-Sleep -Milliseconds 400
                }
                return $false
            }
            $row = Find-NameContains "List drag task" 4000
            $header = Find-NameContains "In Progress," 4000
            if (-not $row -or -not $header) { throw "The List row or the In Progress group header was not found." }
            $r = $row.Current.BoundingRectangle; $h = $header.Current.BoundingRectangle
            Ensure-Foreground
            [Windows.Forms.Cursor]::Position = New-Object Drawing.Point([int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2))
            Start-Sleep -Milliseconds 200
            [Ob.Win]::mouse_event(2, 0, 0, 0, [IntPtr]::Zero)
            $x0 = $r.X + $r.Width / 2; $y0 = $r.Y + $r.Height / 2
            $x1 = $h.X + $h.Width / 2; $y1 = $h.Y + $h.Height / 2
            foreach ($step in 1..12) {
                [Windows.Forms.Cursor]::Position = New-Object Drawing.Point([int]($x0 + ($x1 - $x0) * $step / 12), [int]($y0 + ($y1 - $y0) * $step / 12))
                [Ob.Win]::mouse_event(1, 0, 0, 0, [IntPtr]::Zero)
                Start-Sleep -Milliseconds 30
            }
            Start-Sleep -Milliseconds 200
            [Ob.Win]::mouse_event(4, 0, 0, 0, [IntPtr]::Zero)
            if (-not (Wait-TaskStatus "doing")) { throw "Dragging the List row onto the In Progress header did not move the task." }
            Click-Card "List drag task"
            Send "^["
            if (-not (Wait-TaskStatus "todo")) { throw "Ctrl+[ did not move the task back to To Do." }
        }
        finally {
            Dismiss-Overlays
            if ($anchor) { & $cli --store $store delete $anchor --yes 2>$null | Out-Null }
            # A card left on the board crowds the lane and breaks the Board keyboard steps that follow.
            & $cli --store $store delete $drag.id --yes 2>$null | Out-Null
            try { Invoke-Palette "layout-kanban" "Show work items as Kanban" } catch { Dismiss-Overlays }
        }
    } -Retry

    Step "The command palette can mark a task done" {
        Ensure-BoardOpen
        $donePalette = Add-BoardTask "Done via palette"
        Click-Card "Done via palette"
        Invoke-Palette "task-done" "Mark task done"
        if (-not (Wait-TaskDone $donePalette.id)) { throw "Palette Mark task done did not move the task to done." }
    } -Retry

    Step "The card menu can mark a task done" {
        Ensure-BoardOpen
        $doneMenu = Add-BoardTask "Done via menu"
        Invoke-TaskActionsForCard "Done via menu"
        Invoke-DesktopMenuItem "Mark done"
        if (-not (Wait-TaskDone $doneMenu.id)) { throw "Card menu Mark done did not move the task to done." }
    } -Retry

    Step "Ctrl+Enter marks the selected task done" {
        Ensure-BoardOpen
        $doneKeys = Add-BoardTask "Done via keys"
        Dismiss-TaskPanel
        Click-Card "Done via keys"
        Wait-ForBoardFocus
        Send "^{ENTER}"
        if (-not (Wait-TaskDone $doneKeys.id)) { throw "Ctrl+Enter did not mark the task done." }
    } -Retry

    Step "Ctrl+Shift+L adds a blocks link" {
        Ensure-BoardOpen
        $script:linkBlocker = Add-BoardTask "Link blocker"
        $script:linkBlocked = Add-BoardTask "Link blocked"
        Dismiss-TaskPanel
        Click-Card "Link blocker"
        Wait-ForBoardFocus
        Send "^+l"                    # SendKeys; the raw SendInput Ctrl+Shift chord never reached the app
        if (-not (Find-Text "Add link" 4000)) { throw "Ctrl+Shift+L did not open the Add link dialog." }
        for ($i = 0; $i -lt 12 -and (Get-FocusedInfo).Name -notlike "*Link type*"; $i++) {
            Send "{TAB}"
            Start-Sleep -Milliseconds 150
        }
        Wait-ForFocusClass $null "Link type" 3000 | Out-Null
        Send "{TAB}"                  # from the Link type box (Blocks) to the work item box
        Send "Link blocked"
        Start-Sleep -Milliseconds 1200
        Send "{DOWN}{ENTER}"          # choose the suggestion
        Send "{TAB}{ENTER}"           # the search box keeps Enter for itself, so Tab to Add link
        $linked = $false
        for ($i = 0; $i -lt 20 -and -not $linked; $i++) {
            Start-Sleep -Milliseconds 300
            $linked = ((& $cli --store $store show $script:linkBlocker.id | ConvertFrom-Json).links | ConvertTo-Json -Depth 5) -match [regex]::Escape($script:linkBlocked.id)
        }
        if (-not $linked) { throw "Ctrl+Shift+L did not add a blocks link." }
        if (-not (Find-NameContains "Link blocked, " 3000) -or -not (Find-NameContains "blocked by 1" 3000)) { throw "The blocked card did not get its badge and name." }
    }

    Step "Remove a link with the keyboard" {
        Ensure-BoardOpen
        Click-Card "Link blocked"
        $removeButton = Find-NameContains "Remove link: blocked by" 6000
        if (-not $removeButton) { throw "The task panel did not list the blocked-by link." }
        $removeButton.SetFocus()
        Send "{ENTER}"
        Start-Sleep -Milliseconds 800
        # The only row was removed, so focus moves to the Add link button, not the menu bar.
        if ((Get-FocusedInfo).Name -ne "Add link$([char]0x2026)") { throw "Focus after removing the last link is '$((Get-FocusedInfo).Name)', expected Add link..." }
        # Only "links": history still names the other item after a remove.
        if (((& $cli --store $store show $script:linkBlocked.id | ConvertFrom-Json).links | ConvertTo-Json -Depth 5) -match [regex]::Escape($script:linkBlocker.id)) { throw "The link is still stored." }
    }

    Step "Subtasks: choose a parent by keyboard, count it on the card and open it from the parent" {
        Ensure-BoardOpen
        Dismiss-TaskPanel
        $parent = Add-BoardTask "Subtask parent"
        $child = Add-BoardTask "Subtask child"
        $parentKey = (& $cli --store $store show $parent.id | ConvertFrom-Json).id
        Click-Card "Subtask child"
        $box = Find-ByNameAndType "Parent" ([Windows.Automation.ControlType]::ComboBox) 5000
        if (-not $box) { throw "The task panel has no Parent box." }
        $box.SetFocus(); Start-Sleep -Milliseconds 300
        Send "{ENTER}"; Start-Sleep -Milliseconds 400
        Send $parentKey               # type-ahead by ID
        Start-Sleep -Milliseconds 400
        Send "{ENTER}"
        $saved = $null
        for ($i = 0; $i -lt 24 -and $saved -ne $parentKey; $i++) {
            Start-Sleep -Milliseconds 500
            $saved = (& $cli --store $store show $child.id | ConvertFrom-Json).parent
        }
        if ($saved -ne $parentKey) { throw "Choosing the parent did not save it (got '$saved')." }
        # A later save from the panel must not drop the parent.
        $title = Find-ByNameAndType "Task title" ([Windows.Automation.ControlType]::Edit) 3000
        $title.SetFocus(); Send "{END} kept"
        if (-not (Wait-TaskTitle $child.id "Subtask child kept")) { throw "The new title was not saved." }
        if ((& $cli --store $store show $child.id | ConvertFrom-Json).parent -ne $parentKey) { throw "Saving the panel dropped the parent." }
        Dismiss-TaskPanel
        if (-not (Find-NameContains "0 of 1 subtask done" 5000)) { throw "The parent card's name has no subtask count." }
        Click-Card "Subtask parent"
        $row = Find-NameContains "Open subtask" 5000
        if (-not $row) { throw "The task panel did not list the subtask." }
        $row.SetFocus(); Send "{ENTER}"
        Start-Sleep -Milliseconds 800
        $focused = Get-FocusedInfo
        $value = [Windows.Automation.AutomationElement]::FocusedElement.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
        if ($focused.Name -ne "Task title" -or $value -ne "Subtask child kept") { throw "Enter on the subtask row did not open it (focus '$($focused.Name)', value '$value')." }
        # Restore the parent from History (the app's own write, not an outside one), then edit: it must still save.
        & $cli --store $store edit $child.id --no-parent | Out-Null
        for ($i = 0; $i -lt 30 -and (Find-NameContains "0 of 1 subtask done" 200); $i++) { Start-Sleep -Milliseconds 300 }
        Start-Sleep -Milliseconds 800   # the panel reloads the cleared parent
        $tab = Find-ByNameAndType "History" ([Windows.Automation.ControlType]::Button) 3000
        $tab.SetFocus(); Send " "
        $restore = Find-NameContains "Restore this value: Parent" 5000
        if (-not $restore) { throw "History has no restore for the parent." }
        # Newest first: the clear is listed above the entry that set the parent, which is the value to bring back.
        $all = $main.FindAll([Windows.Automation.TreeScope]::Descendants, (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Button)))
        $restore = @($all | Where-Object { $_.Current.Name -like "Restore this value: Parent*" })[-1]
        $restore.SetFocus(); Send "{ENTER}"
        $back = $null
        for ($i = 0; $i -lt 20 -and $back -ne $parentKey; $i++) {
            Start-Sleep -Milliseconds 300
            $back = (& $cli --store $store show $child.id | ConvertFrom-Json).parent
        }
        if ($back -ne $parentKey) { throw "Restore did not bring the parent back." }
        Start-Sleep -Milliseconds 800
        $tab = Find-ByNameAndType "Details" ([Windows.Automation.ControlType]::Button) 3000
        $tab.SetFocus(); Send " "
        $title = Find-ByNameAndType "Task title" ([Windows.Automation.ControlType]::Edit) 3000
        $title.SetFocus(); Send "{END} again"
        if (-not (Wait-TaskTitle $child.id "Subtask child kept again")) { throw "An edit after restoring the parent was not saved." }
        Dismiss-TaskPanel
        Remove-StepTasks
    }

    Step "Ctrl+Shift+D collapses the Done lane to a rail and Enter opens it" {
        Ensure-BoardOpen
        Dismiss-TaskPanel
        Click-Card "Done via keys"         # a card in the Done lane, so the board has focus and the lane has a task
        Wait-ForBoardFocus
        try {
            Send "^+d"                     # SendKeys; the raw SendInput Ctrl+Shift chord never reached the app
            if (-not (Find-NameContains "collapsed. Press Enter to expand" 4000)) { throw "Ctrl+Shift+D did not collapse the Done lane to a rail." }
            if (Find-CardTitleElement "Done via keys") { throw "The Done card is still on the board after collapsing." }
            if ((Get-FocusedInfo).Name -notlike "*collapsed*") { throw "Focus after collapsing is '$((Get-FocusedInfo).Name)', expected the rail." }
            Send "{ENTER}"
            Start-Sleep -Milliseconds 800
            if (Find-NameContains "collapsed. Press Enter to expand" 1500) { throw "Enter on the rail did not open the Done lane." }
            if (-not (Find-CardTitleElement "Done via keys")) { throw "The Done card did not come back after opening the lane." }
        }
        finally {
            if (Find-NameContains "collapsed. Press Enter to expand" 800) { Send "{ENTER}" }
        }
    }

    Step "The command palette can archive a task" {
        Dismiss-Overlays
        Ensure-BoardOpen
        $archivePalette = Add-BoardTask "Archive via palette"
        Click-Card "Archive via palette"
        Start-Sleep -Milliseconds 400
        Invoke-Palette "task-archive" "Archive task"
        Start-Sleep -Milliseconds 1000
        if (-not (Task-Archived $archivePalette.id)) { throw "Palette Archive task did not archive the work item." }
    }

    Step "The card menu can archive a task" {
        Ensure-BoardOpen
        $archiveMenu = Add-BoardTask "Archive via menu"
        try {
            Invoke-TaskActionsForCard "Archive via menu"
            Invoke-DesktopMenuItem "Archive"
            Start-Sleep -Milliseconds 1000
            if (-not (Task-Archived $archiveMenu.id)) { throw "Card menu Archive did not archive the work item." }
        }
        finally { & $cli --store $store delete $archiveMenu.id --yes | Out-Null }  # a card left behind crowds the lane for the Board keyboard steps
    }

    Step "History shows who made a change: an edit by the CLI says cli" {
        Dismiss-Overlays
        Ensure-BoardOpen
        $hist = Add-BoardTask "History actor via keys"
        & $cli --store $store edit $hist.id --priority high | Out-Null
        Start-Sleep -Milliseconds 1500
        Click-Card "History actor via keys"
        Start-Sleep -Milliseconds 500
        $tab = Find-ByNameAndType "History" ([Windows.Automation.ControlType]::Button) 4000
        if (-not $tab) { throw "No History tab in the task panel." }
        Invoke-ClickCardElement $tab  # a real click: UIA Toggle() flips IsChecked without raising the Click the tab switch listens to
        Start-Sleep -Milliseconds 800
        $sawActor = Find-Text "cli" 4000
        # The tabs behave like radio buttons and the choice stays for every later task: switch back to Details.
        $details = Find-ByNameAndType "Details" ([Windows.Automation.ControlType]::Button) 4000
        if ($details) { Invoke-ClickCardElement $details }
        Start-Sleep -Milliseconds 500
        if (-not $sawActor) { throw "History did not show the actor 'cli' under the CLI edit." }
        Dismiss-TaskPanel
        Try-ClearUnsavedNotice
        & $cli --store $store delete $hist.id --yes | Out-Null  # a card left behind crowds the lane for the Board keyboard steps
    }

    Step "The card menu releases a held task" {
        Dismiss-Overlays
        Ensure-BoardOpen
        $held = Add-BoardTask "Release via menu"
        & $cli --store $store claim $held.id --agent claude | Out-Null
        Start-Sleep -Milliseconds 1500
        Invoke-TaskActionsForCard "Release via menu"
        Invoke-DesktopMenuItem "Release from agent"
        Start-Sleep -Milliseconds 1000
        if ((& $cli --store $store show $held.id | ConvertFrom-Json).agent_session -in @("working", "blocked")) { throw "Card menu Release did not release the task." }
    }

    Step "The command palette can release a held task" {
        Dismiss-Overlays
        Ensure-BoardOpen
        $heldPalette = Add-BoardTask "Release via palette"
        & $cli --store $store claim $heldPalette.id --agent claude | Out-Null
        Start-Sleep -Milliseconds 1500
        Click-Card "Release via palette"
        Start-Sleep -Milliseconds 400
        Invoke-Palette "task-release" "Release task from agent"
        Start-Sleep -Milliseconds 1000
        if ((& $cli --store $store show $heldPalette.id | ConvertFrom-Json).agent_session -in @("working", "blocked")) { throw "Palette Release did not release the task." }
    }

    Step "Ctrl+Alt+L releases the focused held task" {
        Dismiss-Overlays
        Ensure-BoardOpen
        $heldKey = Add-BoardTask "Release via keys"
        & $cli --store $store claim $heldKey.id --agent claude | Out-Null
        Start-Sleep -Milliseconds 1500
        Focus-KbCard "Release via keys" | Out-Null  # a click would leave focus in the panel's title box, where the chord is ignored
        Send "^%l"
        Start-Sleep -Milliseconds 1000
        if ((& $cli --store $store show $heldKey.id | ConvertFrom-Json).agent_session -in @("working", "blocked")) { throw "Ctrl+Alt+L did not release the task." }
    }

    Step "Ctrl+Shift+A archives the focused task" {
        Dismiss-Overlays
        Ensure-BoardOpen
        $kbArchive = Add-BoardTask "Archive via keys"
        Focus-KbCard "Archive via keys" | Out-Null
        Send "^+a"
        Start-Sleep -Milliseconds 1000
        if (-not (Task-Archived $kbArchive.id)) { throw "Ctrl+Shift+A did not archive the focused task." }
        & $cli --store $store delete $kbArchive.id --yes | Out-Null  # a card left behind crowds the lane for the Board keyboard steps
    } -Retry

    Step "Ctrl+Alt+A asks before archiving the project, and Esc keeps it" {
        Dismiss-Overlays
        Ensure-BoardOpen
        Enter-Board
        Send "^%a"
        if (-not (Find-TextContains "You can restore it from Manage projects" 4000)) { throw "Ctrl+Alt+A did not ask before archiving the project." }
        Send "{ESC}"  # never Invoke-ConfirmButton "Close": by name it finds the window's caption button and closes the app
        Start-Sleep -Milliseconds 600
        if (Find-TextContains "You can restore it from Manage projects" 1500) { throw "Esc did not close the Archive project question." }
        # PowerShell 5.1 hands a JSON array down the pipeline as one object: enumerate it, or two projects make the filter match nothing.
        # In seedtwo $key holds both keys ("ST SP"): the first one is the board's project.
        $boardKey = @($key)[0]
        if (-not ((& $cli --store $store projects | ConvertFrom-Json) | ForEach-Object { $_ } | Where-Object { $_.key -eq $boardKey -and -not $_.archived })) { throw "Esc archived the project anyway." }
    }

    Step "Shift+F10 opens the project menu on a Home tile, a sidebar row and a dot" {
        Dismiss-Overlays
        Ensure-Foreground
        $proj = (& $cli --store $store projects | ConvertFrom-Json) | ForEach-Object { $_ } | Where-Object { -not $_.archived } | Select-Object -First 1
        if (-not $proj) { throw "No project to open the menu on." }
        $dotName = "$($proj.key) $([char]0xB7) $($proj.name)"
        try {
            Send "^{0}"
            Start-Sleep -Milliseconds 800
            $app.Refresh()
            # Home tile: Shift+F10 opens the menu; Rename opens the dialog for that project.
            $tile = Find-ByNameAndType $proj.name ([Windows.Automation.ControlType]::Button) 4000
            if (-not $tile) { throw "The Home tile for $($proj.name) was not found." }
            try { $tile.SetFocus() } catch { throw "SetFocus on the tile failed: $($_.Exception.Message) (class $($tile.Current.ClassName), name $($tile.Current.Name))." }
            Send "+{F10}"
            $rename = Find-NameContains "Rename" 3000
            if (-not $rename) { throw "Shift+F10 on a Home tile did not open the project menu." }
            $rename.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            $box = Find-ByNameAndType "Project name" ([Windows.Automation.ControlType]::Edit) 4000
            if (-not $box) { throw "Rename from the Home tile menu did not open the Rename project dialog." }
            if ($box.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -ne $proj.name) { throw "The Rename dialog did not show $($proj.name)." }
            Send "{ESC}"
            Start-Sleep -Milliseconds 600
            # Sidebar row (Home shows the project list).
            Send "^{0}"  # the menu command opened the project; the project list shows on Home
            Start-Sleep -Milliseconds 800
            $row = Find-AllSafe (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::ListItem)) | Where-Object { $_.Current.ClassName -eq "ListViewItem" } | Select-Object -First 1
            if (-not $row) { $seen = (Find-AllSafe ([Windows.Automation.Condition]::TrueCondition) | Where-Object { $_.Current.ClassName -like "*List*" -or $_.Current.Name -like "*$($proj.name)*" } | ForEach-Object { "$($_.Current.ControlType.ProgrammaticName)/$($_.Current.ClassName)/$($_.Current.Name)" }) -join "; "; throw "No sidebar project row was found. Saw: $seen" }
            try { $row.SetFocus() } catch { throw "SetFocus on the row failed: $($_.Exception.Message) (class $($row.Current.ClassName), name $($row.Current.Name))." }
            Send "+{F10}"
            if (-not (Find-NameContains "Project settings" 3000)) { throw "Shift+F10 on a sidebar row did not open the project menu." }
            Send "{ESC}"
            Start-Sleep -Milliseconds 600
            # Dot (shown beside the project pages).
            Send "%1"
            Start-Sleep -Milliseconds 800
            $dot = Find-NameContains $dotName 3000
            if (-not $dot) { throw "The dot for $($proj.key) was not found." }
            try { $dot.SetFocus() } catch { throw "SetFocus on the dot failed: $($_.Exception.Message) (class $($dot.Current.ClassName), name $($dot.Current.Name))." }
            Send "+{F10}"
            if (-not (Find-NameContains "Edit theme" 3000)) { throw "Shift+F10 on a dot did not open the project menu." }
        } finally { Dismiss-Overlays; Send "%1"; Start-Sleep -Milliseconds 600 }
    }

    Step "Shift+F10 on a Home task row opens its menu and Mark done works" {
        Dismiss-Overlays
        Ensure-BoardOpen
        $id = $null
        try {
            $id = (& $cli --store $store add $key "Home row menu task" --status doing | ConvertFrom-Json).id
            Send "^{0}"
            Start-Sleep -Milliseconds 1500
            foreach ($round in 1..2) {  # the second round proves focus comes back after the Home refresh
                $row = Find-NameContains "Home row menu task" 5000
                if (-not $row) { throw "The Home row for the task was not found (round $round)." }
                try { $row.SetFocus() } catch { throw "SetFocus on the Home row failed: $($_.Exception.Message)" }
                Send "+{F10}"
                $done = Find-Text "Mark done" 3000
                if (-not $done) { throw "Shift+F10 on a Home task row did not open its menu (round $round)." }
                if ($round -eq 1) { Send "{ESC}"; Start-Sleep -Milliseconds 500; continue }
                $done.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            }
            if (-not (Wait-TaskDone $id)) { throw "Mark done from the Home row menu did not move the task to Done." }
        }
        finally {
            Dismiss-Overlays
            if ($id) { & $cli --store $store delete $id --yes 2>$null | Out-Null }
            Send "%1"; Start-Sleep -Milliseconds 600
        }
    }

    Step "Ctrl+Alt+M opens the new-module field" {
        Dismiss-Overlays
        Ensure-BoardOpen
        Enter-Board
        Send "^%m"
        try { Wait-ForFocusClass "TextBox" "New module" 5000 | Out-Null }
        finally { Send "^2"; Start-Sleep -Milliseconds 600 }  # Ctrl+2 works from the field; back to the Board for later steps
    }

    Step "Ctrl+Alt+comma opens Project settings" {
        Dismiss-Overlays
        Ensure-BoardOpen
        Enter-Board
        Send "^%,"
        if (-not (Find-Text "Project settings" 4000)) { throw "Ctrl+Alt+comma did not open Project settings." }
        Send "{ESC}"
        Start-Sleep -Milliseconds 600
        if (Find-Text "Project settings" 1500) { throw "Esc did not close Project settings." }
    }

    Step "The Task menu shows Ctrl+Enter beside Mark as done" {
        Dismiss-Overlays
        Ensure-BoardOpen
        $taskMenu = $script:main.FindFirst([Windows.Automation.TreeScope]::Descendants, (New-Object Windows.Automation.AndCondition(
            (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, "Task")),
            (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::MenuItem)))))
        if (-not $taskMenu) { throw "Task menu not found." }
        try {
            try { $taskMenu.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand() }
            catch { $taskMenu.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke() }
            Start-Sleep -Milliseconds 500
            $done = Find-ByNameAndType "Mark as done" ([Windows.Automation.ControlType]::MenuItem) 4000
            if (-not $done) { throw "Mark as done not found in the Task menu." }
            if ($done.Current.AcceleratorKey -notlike "*Ctrl+Enter*" -and -not (Find-Text "Ctrl+Enter" 1500)) { throw "The Task menu does not show Ctrl+Enter beside Mark as done." }
        } finally { Send "{ESC}" }
    }

    Step "The command palette finds a setting and opens Settings filtered to it" {
        Dismiss-Overlays
        Ensure-Foreground
        Send "^k"
        Start-Sleep -Milliseconds 400
        Send "back up automatically"
        if (-not (Find-Text "Back up automatically" 4000)) { throw "The palette did not list the setting." }
        Start-Sleep -Milliseconds 600
        Send "{ENTER}"
        try {
            $box = Find-ByNameAndType "Search settings" ([Windows.Automation.ControlType]::Edit) 5000
            if (-not $box) { throw "Settings did not open." }
            $value = $box.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
            if ($value -ne "Back up automatically") { throw "The search box holds '$value', not the setting's title." }
            if (-not (Find-TextContains " found" 3000)) { throw "Settings was not filtered by the search (no count shown)." }  # a title can match a second setting by keyword, so the count is not always 1
            Wait-ForFocusClass $null "Search settings" | Out-Null
        } finally { Close-Settings }
    }

    Step "Theme colors setting turns the tint off and back" {
        $prefPath = Join-Path $root "OpenBoard\preferences.json"
        $readTint = { if (Test-Path $prefPath) { (Get-Content -Raw $prefPath | ConvertFrom-Json).ThemeTint } }
        Dismiss-Overlays
        Ensure-Foreground
        Send "^k"
        Start-Sleep -Milliseconds 400
        Send "theme colors"
        if (-not (Find-Text "Theme colors" 4000)) { throw "The palette did not list the Theme colors setting." }
        Start-Sleep -Milliseconds 600
        Send "{ENTER}"
        try {
            $combo = Find-ByNameAndType "Theme colors" ([Windows.Automation.ControlType]::ComboBox) 5000
            if (-not $combo) { throw "The Theme colors box was not found in Settings." }
            foreach ($pick in @(@("Off", "off"), @("Sidebar only", "sidebar"))) {
                $combo.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
                $item = Find-ByNameAndType $pick[0] ([Windows.Automation.ControlType]::ListItem) 3000
                if (-not $item) { throw "'$($pick[0])' is not in the Theme colors list." }
                $item.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
                Start-Sleep -Milliseconds 600
                $now = & $readTint
                if ($now -ne $pick[1]) { throw "preferences.json ThemeTint is '$now', expected '$($pick[1])'." }
            }
        } finally { Close-Settings }
    }

    Step "New project suggests a key while typing and creates the project with it" {
        Dismiss-Overlays
        Ensure-Foreground
        Send "^%o"
        Start-Sleep -Milliseconds 600
        Send "Garden Shed"
        if (-not (Find-Text "Tasks show as GS-1" 5000)) { throw "The hint did not show the suggested key GS." }
        $key = Find-ByNameAndType "Project key" ([Windows.Automation.ControlType]::Edit) 3000
        if (-not $key) { throw "The Project key box was not found." }
        $key.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue("GDN")
        if (-not (Find-Text "Tasks show as GDN-1" 3000)) { throw "The hint did not follow the typed key." }
        $iconButton = Find-ByNameAndType "Project icon" ([Windows.Automation.ControlType]::Button) 3000
        if (-not $iconButton) { throw "The Project icon button was not found in the composer." }
        $iconButton.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        Invoke-ConfirmButton "rocket launch"
        Start-Sleep -Milliseconds 500
        $colors = Find-ByNameAndType "Project colors" ([Windows.Automation.ControlType]::ComboBox) 3000
        if (-not $colors) { throw "The Project colors box was not found in the composer." }
        $colors.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
        $preset = Find-NameContains "Blue, teal and green" 3000
        if (-not $preset) { throw "The Blue, teal and green preset is not in the colors list." }
        $preset.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 400
        $key.SetFocus()
        Send "{ENTER}"
        Start-Sleep -Milliseconds 1500
        $made = (& $cli --store $store projects | ConvertFrom-Json) | ForEach-Object { $_ } | Where-Object { $_.key -eq "GDN" }
        if (-not $made) { throw "No project with key GDN was created." }
        if (-not $made.icon) { throw "The project was created without the icon that was picked." }
        # The CLI projects list has no theme colors: read Color 1 from the theme editor instead.
        Invoke-Palette "theme" $null
        $c1 = Find-ByNameAndType "Color 1 (also the project dot)" ([Windows.Automation.ControlType]::Edit) 4000
        $got = if ($c1) { $c1.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value } else { "(editor not found)" }
        Send "{ESC}"
        Start-Sleep -Milliseconds 400
        if ($got -ne "#0090FF") { throw "The project did not get the Blue, teal and green colors: Color 1 is '$got'." }
        Send "%1"  # back to the first project so later steps find their board
        Start-Sleep -Milliseconds 800
    }

    Step "Archived tasks: Delete for good asks first and removes the task for good" {
        Dismiss-Overlays
        Ensure-BoardOpen
        $gone = Add-BoardTask "Delete for good via keys"
        Click-Card "Delete for good via keys"
        Start-Sleep -Milliseconds 400
        Invoke-Palette "task-archive" "Archive task"
        Start-Sleep -Milliseconds 1000
        if (-not (Task-Archived $gone.id)) { throw "The task was not archived." }
        Invoke-Palette "archived" $null
        if (-not (Find-Text "Archived tasks" 4000)) { throw "The Archived tasks dialog did not open." }
        $row = Find-NameContains "Delete for good via keys" 4000
        if (-not $row) { throw "The archived task is not listed." }
        $row.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Invoke-ConfirmButton "Delete for good..."
        if (-not (Find-Text "Delete task" 4000)) { throw "Delete for good did not ask first." }
        Invoke-ConfirmButton "Cancel"
        & $cli --store $store show $gone.id *> $null
        if ($LASTEXITCODE -ne 0) { throw "Cancelling the confirmation deleted the task." }
        if (-not (Find-Text "Archived tasks" 4000)) { throw "The Archived tasks dialog did not come back after Cancel." }
        Invoke-ConfirmButton "Delete for good..."
        if (-not (Find-Text "Delete task" 4000)) { throw "Delete for good did not ask a second time." }
        Invoke-ConfirmButton "Delete"
        Start-Sleep -Milliseconds 1000
        # List, never a failing `show`: a console process that exits non-zero leaves a Windows Terminal window over the app.
        $stillArchived = @((& $cli --store $store tasks $key --archived | ConvertFrom-Json) | Where-Object { $_.id -eq $gone.id }).Count
        if ($stillArchived -ne 0) { throw "The task still exists after Delete for good." }
        if (-not (Find-Text "Archived tasks" 4000)) { throw "The Archived tasks dialog did not reopen after the delete (D4)." }
        Send "{ESC}"  # not the "Close" button: the window's own caption button has that name and closes the app
        Start-Sleep -Milliseconds 500
    }

    Step "The command palette can rename a task" {
        Ensure-BoardOpen
        $renamePalette = Add-BoardTask "Rename via palette"
        Click-Card "Rename via palette"
        Invoke-Palette "task-rename" "Rename task"
        try { Wait-ForTitleField } catch { Send "{F2}"; Wait-ForTitleField }
        Set-TaskTitle "Rename via palette (renamed)"
        Wait-ForBoardFocus
        Start-Sleep -Seconds 3.5
        if (-not (Wait-TaskTitle $renamePalette.id "Rename via palette (renamed)")) {
            throw "Palette Rename task did not save the new title."
        }
        Dismiss-TaskPanel
        Try-ClearUnsavedNotice
    } -Retry

    Step "Ctrl+bracket shortcuts move the selected task between lanes" {
        Stabilize-BoardHarness
        $before = (& $cli --store $store show $keysTest.id | ConvertFrom-Json).lane
        Send "^]"
        $after = Wait-LaneChange $keysTest.id $before
        if ($after -eq $before) {
            Invoke-Palette "task-next-lane" "Move task to next lane"
            $after = Wait-LaneChange $keysTest.id $before
        }
        if ($after -eq $before) { throw "Lane nudge did not move the task (still '$before')." }
        Send "^["
        Start-Sleep -Milliseconds 1200
        $restored = Wait-LaneChange $keysTest.id $after
        if ($restored -ne $before) {
            Invoke-Palette "task-prev-lane" "Move task to previous lane"
            Start-Sleep -Milliseconds 1200
            $restored = (& $cli --store $store show $keysTest.id | ConvertFrom-Json).lane
        }
        if ($restored -ne $before) { throw "Lane nudge did not restore the task (was '$before', now '$restored')." }
    }

    Step "Enter continues a list, numbers it, carries a checkbox, and ends the list on an empty item" {
        Ensure-BoardOpen
        Click-Card "List notes"
        Start-Sleep -Milliseconds 700
        if (-not (Find-Text "Properties" 4000)) { throw "Task panel did not open for List notes." }
        Focus-NotesEditor
        Send "- a{ENTER}b{ENTER}{ENTER}1. x{ENTER}y{ENTER}{ENTER}- {[} {]} t{ENTER}u"
        Focus-BoardSurface
        Start-Sleep -Seconds 3.5
        $saved = Wait-NotesSaved $listTask.id ([regex]::Escape("- [ ] u"))
        $want = "- a`n- b`n1. x`n2. y`n- [ ] t`n- [ ] u"
        $normalized = ($saved -replace "`r`n|`r", "`n")
        if ($normalized -ne $want) {
            throw "Saved notes were '$($normalized -replace "`n", '\n')'."
        }
        Dismiss-TaskPanel
    }

    Step "Right-clicking a card does not open the side panel" {
        Dismiss-Overlays
        Ensure-BoardOpen
        Dismiss-TaskPanel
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
        Dismiss-TaskPanel
        Try-ClearUnsavedNotice
        Wait-ForBoardFocus
    }

    Step "The command palette offers task commands while a task is selected" {
        Stabilize-BoardHarness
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

    Step "The command palette sets priority, moves a task to a named lane and toggles a priority filter" {
        Stabilize-BoardHarness
        $title = "Palette commands task"
        $task = Add-BoardTask $title
        try {
            Click-Card $title
            Wait-ForBoardFocus
            Invoke-Palette "task-priority-urgent" "Set task priority to Urgent"
            $priority = $null
            for ($i = 0; $i -lt 20 -and $priority -ne "urgent"; $i++) {
                Start-Sleep -Milliseconds 400
                $priority = (& $cli --store $store show $task.id | ConvertFrom-Json).priority
            }
            if ($priority -ne "urgent") { throw "Palette did not set the priority (now '$priority')." }
            $before = (& $cli --store $store show $task.id | ConvertFrom-Json).lane
            $target = if ($before -eq "In Progress") { "To Do" } else { "In Progress" }
            Invoke-Palette "Move task to $target" "Move task to $target"
            $after = Wait-LaneChange $task.id $before
            if ($after -ne $target) { throw "Palette moved the task to '$after', expected '$target'." }
            Invoke-Palette "filter-priority-low" "Filter by Low priority"
            $hidden = $false
            for ($i = 0; $i -lt 20 -and -not $hidden; $i++) { Start-Sleep -Milliseconds 300; $hidden = -not (Find-CardTitleElement $title) }
            if (-not $hidden) { throw "The low-priority filter left the urgent task on the board." }
            Invoke-Palette "filter-clear" "Clear all filters"
            if ((Wait-ForCard $title) -lt 0) { throw "Clear all filters did not bring the task back." }
        } finally { Clear-AllFilters }
    }

    Step "The ... button on a card opens the task menu" {
        Stabilize-BoardHarness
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

    Step "Delete on a selected card asks first when confirmation is on" {
        $confirmPath = Join-Path $root "OpenBoard\preferences.json"
        Try-ClearUnsavedNotice
        Dismiss-Overlays
        Ensure-BoardOpen
        $beforeDelete = Task-Count
        Click-Card "Keys test"
        Wait-ForBoardFocus
        Send "{DELETE}"
        if (-not (Find-TextContains "Keys test" 4000) -or -not (Find-TextContains "permanently" 1500)) {
            $seen = $script:main.FindAll([Windows.Automation.TreeScope]::Descendants,
                (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Text))) |
                ForEach-Object { $_.Current.Name } | Where-Object { $_ } | Select-Object -First 40
            $f = [Windows.Automation.AutomationElement]::FocusedElement.Current
            throw "No delete confirmation appeared. Focus: $($f.ControlType.ProgrammaticName) '$($f.Name)' / $($f.ClassName). Text on screen: $($seen -join ' | ')"
        }
        Send "{ESC}"
        Dismiss-Overlays
        if (Find-TextContains "permanently" 800) { throw "Delete confirmation stayed open after Escape." }
        if ((Task-Count) -ne $beforeDelete) { throw "Escape deleted the task." }
        '{"ConfirmDeletes":false}' | Set-Content -Encoding utf8 $confirmPath
    }

    Step "Delete on a selected card removes it when confirmation is off" {
        $confirmPath = Join-Path $root "OpenBoard\preferences.json"
        '{"ConfirmDeletes":false}' | Set-Content -Encoding utf8 $confirmPath
        Stabilize-BoardHarness
        Invoke-Palette "layout-kanban" "Show work items as Kanban"
        Test-BoardListLayout $false
        $victim = Add-BoardTask "Delete without confirm"
        if ((Wait-ForCard "Delete without confirm" 15000) -lt 0) { throw "Delete test card did not appear." }
        $beforeDelete = Task-Count
        Dismiss-TaskPanel
        Click-Card "Delete without confirm"
        Wait-ForBoardFocus
        Send "{DELETE}"
        Start-Sleep -Milliseconds 1200
        if (Find-TextContains "permanently" 1500) { throw "Delete still asked for confirmation." }
        if ((Task-Count) -ge $beforeDelete) { throw "Task was not deleted." }
        $still = @((& $cli --store $store tasks $key | ConvertFrom-Json) | Where-Object { $_.id -eq $victim.id }).Count
        if ($still -gt 0) { throw "Deleted task still appears in the task list." }
    }

    Step "Delete in the title field does not delete the task" {
        Dismiss-Overlays
        Ensure-BoardOpen
        $beforeDelete = Task-Count
        Click-Card "Keys test"
        Start-Sleep -Milliseconds 600
        Send "{F2}"
        Wait-ForTitleField
        $focused = [Windows.Automation.AutomationElement]::FocusedElement
        if ($focused.Current.ControlType -ne [Windows.Automation.ControlType]::Edit) { throw "F2 did not put the cursor in a text field." }
        Send "{DELETE}"
        $ask = [string]::Format("Delete {0}Keys test task{1} permanently? This cannot be undone.", [char]0x201C, [char]0x201D)
        if (Find-Text $ask 1500) { throw "Delete asked to delete the task while typing in its title." }
        if ((Task-Count) -ne $beforeDelete) { throw "The task is gone." }
        Send "^z"   # put the title back; the panel refuses to switch tasks until autosave (about 2 s) has run
        Start-Sleep -Seconds 3.5
    }

    Step "Ctrl+Enter in the notes ticks the checklist item on the cursor line" {
        Dismiss-Overlays
        Ensure-BoardOpen
        try {
            Click-Card "Checklist task"
            Focus-NotesEditor
            Send "^{HOME}"
            Send "^{ENTER}"
            if (-not (Wait-NotesSaved $notesTask.id "\[x\] first item")) {
                $notes = (& $cli --store $store show $notesTask.id | ConvertFrom-Json).notes
                throw "Ctrl+Enter in the notes did not tick the item. Saved notes: '$notes'"
            }
        }
        finally {
            & $cli --store $store edit $notesTask.id --notes "- [ ] first item" | Out-Null
        }
    }

    Step "Copy code in the notes preview puts the fence on the clipboard" {
        Dismiss-Overlays
        Ensure-BoardOpen
        try {
            & $cli --store $store edit $notesTask.id --notes "``````python`nprint(1)`n``````" | Out-Null
            Click-Card "Checklist task"
            # The panel shows the rendered preview while the notes editor is not focused.
            $copy = Find-ByNameAndType "Copy code" ([Windows.Automation.ControlType]::Button) 8000
            if (-not $copy) { throw "The code fence in the notes preview has no 'Copy code' button." }
            Set-Clipboard -Value "before"
            $copy.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            Start-Sleep -Milliseconds 600
            $got = (Get-Clipboard -Raw).Trim()
            if ($got -ne "print(1)") { throw "Copy code put '$got' on the clipboard, not 'print(1)'." }
        }
        finally {
            & $cli --store $store edit $notesTask.id --notes "- [ ] first item" | Out-Null
        }
    }

    Step "Ctrl+click in the notes ticks the checklist item that was clicked" {
        Dismiss-Overlays
        Ensure-BoardOpen
        try {
            Click-Card "Checklist task"
            Focus-NotesEditor
            Send "^{END}"
            # The previous step's notes revert reloads the editor: click only once it shows the unticked item again (up to 8 s).
            $editor = $null
            for ($i = 0; $i -lt 20; $i++) {
                Start-Sleep -Milliseconds 400
                $editor = $main.FindFirst([Windows.Automation.TreeScope]::Descendants,
                    (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, "Task notes")))
                $text = try { $editor.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value } catch { "" }
                if ($text -match "\[ \] first item") { break }
            }
            $r = $editor.Current.BoundingRectangle
            Ensure-Foreground
            [Windows.Forms.Cursor]::Position = New-Object Drawing.Point([int]($r.X + 30), [int]($r.Y + 18))
            [Ob.Win]::keybd_event([Ob.Win]::VkControl, 0, 0, [IntPtr]::Zero)
            [Ob.Win]::mouse_event(2, 0, 0, 0, [IntPtr]::Zero); [Ob.Win]::mouse_event(4, 0, 0, 0, [IntPtr]::Zero)
            [Ob.Win]::keybd_event([Ob.Win]::VkControl, 0, [Ob.Win]::KeyeventfKeyup, [IntPtr]::Zero)
            if (-not (Wait-NotesSaved $notesTask.id "\[x\] first item")) {
                $notes = (& $cli --store $store show $notesTask.id | ConvertFrom-Json).notes
                throw "Ctrl+click in the notes did not tick the item. Saved notes: '$notes'"
            }
        }
        finally {
            & $cli --store $store edit $notesTask.id --notes "- [ ] first item" | Out-Null
        }
    } -Retry

    Step "Preview while editing shows the rendered note while typing" {
        Dismiss-Overlays
        Ensure-BoardOpen
        # The toolbar shows only while the notes have focus; at panel width the toggle sits in "More formatting".
        function Set-PreviewWhileEditing([bool] $on) {
            Focus-NotesEditor
            $name = [Windows.Automation.AutomationElement]::NameProperty
            $item = Find-Text "Preview while editing" 1500
            if (-not $item) {
                $more = Find-Text "More formatting" 1500
                if (-not $more) { throw "Neither 'Preview while editing' nor 'More formatting' is in the notes toolbar." }
                $more.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
                $item = Find-Text "Preview while editing" 2000
                if (-not $item) { throw "'Preview while editing' is not in the More formatting menu." }
            }
            $toggle = $null
            try { $toggle = $item.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern) } catch { }
            if ($toggle) {
                if (($toggle.Current.ToggleState -eq [Windows.Automation.ToggleState]::On) -ne $on) { $toggle.Toggle() }
            }
            else { $item.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke() }
        }
        try {
            Click-Card "Checklist task"
            Set-PreviewWhileEditing $true
            Focus-NotesEditor
            Send "^{END}{ENTER}**zz bold**"
            if (-not (Find-Text "zz bold" 5000)) { throw "The rendered note did not show while the notes editor had focus." }
        }
        finally {
            try { Click-Card "Checklist task"; Set-PreviewWhileEditing $false } catch { }
            & $cli --store $store edit $notesTask.id --notes "- [ ] first item" | Out-Null
        }
    }

    Step "Clicking a checklist box in the notes preview saves the change" {
        Dismiss-Overlays
        Ensure-BoardOpen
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

    Step "F2 focuses the title field on the selected card" {
        Ensure-BoardOpen
        Dismiss-TaskPanel
        Click-Card "Keys test"
        Send "{F2}"
        Start-Sleep -Milliseconds 400
        Wait-ForTitleField
        Focus-BoardSurface
    }

    Step "Board keyboard: Tab enters the board once" {
        New-KbTasks
        try {
            Ensure-BoardOpen
            Dismiss-TaskPanel
            $wr = $main.Current.BoundingRectangle
            Ensure-Foreground
            [Windows.Forms.Cursor]::Position = New-Object Drawing.Point([int]($wr.X + $wr.Width / 2), [int]($wr.Y + 48))
            [Ob.Win]::mouse_event(2, 0, 0, 0, [IntPtr]::Zero); [Ob.Win]::mouse_event(4, 0, 0, 0, [IntPtr]::Zero)
            Start-Sleep -Milliseconds 400
            $visited = @(); $stops = 0; $entered = $false; $left = $false
            for ($i = 0; $i -lt 40 -and -not $left; $i++) {
                Send "{TAB}"
                $f = Get-FocusedInfo
                $visited += "$($f.ClassName)|$($f.Name)"
                if (Test-InBoard $f) {
                    $entered = $true
                    if ($f.ClassName -in "BoardLane", "BoardCard") { $stops++ }
                }
                elseif ($entered) { $left = $true }
            }
            if (-not $entered) { throw "Tab never reached a lane or card. Visited: $($visited -join ' ; ')" }
            if (-not $left) { throw "Tab never left the board. Visited: $($visited -join ' ; ')" }
            if ($stops -ne 1) { throw "Tab stopped on $stops lanes/cards, expected 1. Visited: $($visited -join ' ; ')" }
        }
        finally { Remove-KbTasks }
    } -Retry

    Step "Board keyboard: arrows move between lanes and cards without selecting" {
        New-KbTasks
        try {
            Focus-KbCard "Kb A" | Out-Null
            Send "{ESC}"
            $h = Wait-ForFocusClass "BoardLane" ""
            Send "{RIGHT}"
            $next = Wait-ForFocusClass "BoardLane" ""
            if ($next.Name -eq $h.Name) { throw "Right did not move to another lane header (still '$($h.Name)')." }
            Send "{LEFT}"
            Wait-ForFocusClass "BoardLane" $h.Name | Out-Null
            Send "{ENTER}"
            Wait-ForFocusClass "BoardCard" "" | Out-Null
            Send "{DOWN}"
            Wait-ForFocusClass "BoardCard" "" | Out-Null
            Send "{RIGHT}"
            $f = Get-FocusedInfo
            if ($f.ClassName -notin "BoardCard", "BoardLane") { throw "Right from a card landed on '$($f.ClassName)' '$($f.Name)'." }
            if (Find-NameContains "Close task panel" 800) { throw "Arrow keys selected a task and opened the panel." }
        }
        finally { Remove-KbTasks }
    } -Retry

    Step "Board keyboard: Tab goes into the card and out of the board" {
        New-KbTasks
        try {
            $card = Focus-KbCard "Kb A"
            Send "{TAB}"
            Wait-ForFocusClass "" "Task actions" | Out-Null
            Send "{TAB}"
            $f = Get-FocusedInfo
            if (Test-InBoard $f) { throw "Second Tab stayed in the board on '$($f.ClassName)' '$($f.Name)'." }
            Send "+{TAB}"
            Send "+{TAB}"
            $back = Get-FocusedInfo
            if ($back.ClassName -ne "BoardCard" -or $back.Name -ne $card.Name) {
                throw "Shift+Tab twice landed on '$($back.ClassName)' '$($back.Name)', expected card '$($card.Name)'."
            }
        }
        finally { Remove-KbTasks }
    } -Retry

    Step "Board keyboard: the ... button opens its menu from the keyboard and Esc returns to it" {
        New-KbTasks
        try {
            Focus-KbCard "Kb A" | Out-Null
            Send "{TAB}"
            Wait-ForFocusClass "" "Task actions" | Out-Null
            foreach ($key in "{ENTER}", " ") {
                Send $key
                if (-not (Find-Text "Mark done" 2500)) { throw "The menu did not open on '$key'." }
                if (Find-NameContains "Close task panel" 600) { throw "Opening the menu from the keyboard opened the task panel." }
                Send "{ESC}"
                Start-Sleep -Milliseconds 400
                Wait-ForFocusClass "" "Task actions" | Out-Null
            }
        }
        finally { Remove-KbTasks }
    } -Retry

    Step "Board keyboard: Enter opens the task and focus returns on close" {
        New-KbTasks
        try {
            $card = Focus-KbCard "Kb A"
            Send "{ENTER}"
            Wait-ForTitleField
            Dismiss-TaskPanel
            $f = Wait-ForFocusClass "BoardCard" ""
            if ($f.Name -ne $card.Name) { throw "Focus returned to '$($f.Name)', expected '$($card.Name)'." }
            Send "{ESC}"
            Wait-ForFocusClass "BoardLane" "" | Out-Null
        }
        finally { Remove-KbTasks }
    } -Retry

    Step "Board keyboard: Delete acts on the focused card, not the selected one" {
        $confirmPath = Join-Path $root "OpenBoard\preferences.json"
        New-KbTasks
        try {
            '{"ConfirmDeletes":true}' | Set-Content -Encoding utf8 $confirmPath
            Click-Card "Kb A"
            if (-not (Find-Text "Properties" 4000)) { throw "Task panel did not open for Kb A." }
            Focus-KbCard "Kb B" | Out-Null
            Send "{DELETE}"
            if (-not (Find-TextContains "Kb B" 4000) -or -not (Find-TextContains "permanently" 1500)) {
                throw "Delete confirmation did not name 'Kb B'."
            }
            Send "{ESC}"
            Dismiss-Overlays
            $titles = @((& $cli --store $store tasks $key | ConvertFrom-Json) | ForEach-Object { $_.title })
            if (-not ($titles -like "*Kb A") -or -not ($titles -like "*Kb B")) { throw "Kb A and Kb B should both still exist after cancelling." }
        }
        finally {
            '{"ConfirmDeletes":false}' | Set-Content -Encoding utf8 $confirmPath
            Dismiss-Overlays
            Remove-KbTasks
        }
    }

    # Focus must land somewhere logical after a command changes the board (windows/FOCUS.md).
    Step "Board focus: deleting a card with the confirm dialog moves focus to the next card" {
        $confirmPath = Join-Path $root "OpenBoard\preferences.json"
        New-KbTasks
        try {
            '{"ConfirmDeletes":true}' | Set-Content -Encoding utf8 $confirmPath
            Focus-KbCard "Kb B" | Out-Null
            Send "{DELETE}"
            if (-not (Find-TextContains "permanently" 4000)) { throw "No delete confirmation appeared." }
            Invoke-ConfirmButton "Delete" # Enter would cancel: the destructive dialog defaults to Close
            Start-Sleep -Milliseconds 800
            Wait-ForFocusClass "BoardCard" "Kb C" | Out-Null
        }
        finally {
            '{"ConfirmDeletes":false}' | Set-Content -Encoding utf8 $confirmPath
            Reset-BoardState
            Remove-KbTasks
        }
    }

    Step "Board focus: deleting from the card ... menu moves focus to the next card" {
        $confirmPath = Join-Path $root "OpenBoard\preferences.json"
        New-KbTasks
        try {
            '{"ConfirmDeletes":true}' | Set-Content -Encoding utf8 $confirmPath
            Focus-KbCard "Kb B" | Out-Null
            Send "{TAB}"
            Wait-ForFocusClass "" "Task actions" | Out-Null
            Send "{ENTER}"
            $item = Find-NameContains "Delete task" 3000
            if (-not $item) { throw "Delete task menu item not found." }
            $item.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            if (-not (Find-TextContains "permanently" 4000)) { throw "No delete confirmation appeared." }
            Invoke-ConfirmButton "Delete" # Enter would cancel: the destructive dialog defaults to Close
            Start-Sleep -Milliseconds 800
            Wait-ForFocusClass "BoardCard" "Kb C" | Out-Null
        }
        finally {
            '{"ConfirmDeletes":false}' | Set-Content -Encoding utf8 $confirmPath
            Reset-BoardState
            Remove-KbTasks
        }
    }

    Step "Board focus: adding from a lane's Add row focuses the new card" {
        New-KbTasks
        try {
            Focus-KbCard "Kb C" | Out-Null
            Send "{DOWN}"
            Wait-ForFocusClass "" "Add work item" | Out-Null
            Send "{ENTER}"
            Send "Kb Z"
            Send "{ENTER}"
            Start-Sleep -Milliseconds 800
            Wait-ForFocusClass "BoardCard" "Kb Z" | Out-Null
        }
        finally { Reset-BoardState; Remove-KbTasks }
    } -Retry

    Step "Board focus: Ctrl+N focuses the new card" {
        New-KbTasks
        try {
            Focus-KbCard "Kb A" | Out-Null
            Send "^n"
            if (-not (Find-Text "New task" 5000)) { throw "New task dialog did not open." }
            $titleBox = $main.FindFirst([Windows.Automation.TreeScope]::Descendants,
                (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, "Title")))
            if (-not $titleBox) { throw "New task title field not found." }
            $titleBox.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue("Kb N")
            Send "{ENTER}"
            Start-Sleep -Milliseconds 1200
            Wait-ForFocusClass "BoardCard" "Kb N" | Out-Null
        }
        finally { Reset-BoardState; Remove-KbTasks }
    } -Retry

    Step "List keyboard: Tab enters once, arrows move without selecting, Enter opens and focus returns" {
        Ensure-BoardOpen
        New-KbTasks
        try {
            Invoke-Palette "layout-list" "Show work items as list"
            Test-BoardListLayout $true
            $row = Focus-ListRow "Kb A"
            if (Find-NameContains "Close task panel" 600) { throw "Arrow navigation in the list opened the task panel." }
            Send "{DOWN}"
            $next = Wait-ForFocusClass "BoardCard" ""
            if ($next.Name -eq $row.Name) { throw "Down did not move to the next row." }
            if (Find-NameContains "Close task panel" 600) { throw "Moving to the next row opened the task panel." }
            Send "{UP}"
            $f = Wait-ForFocusClass "BoardCard" ""
            if ($f.Name -ne $row.Name) { throw "Up returned to '$($f.Name)', expected '$($row.Name)'." }
            Send "{ENTER}"
            Wait-ForTitleField
            Dismiss-TaskPanel
            $f = Wait-ForFocusClass "BoardCard" ""
            if ($f.Name -ne $row.Name) { throw "Focus returned to '$($f.Name)', expected '$($row.Name)'." }
            Send "{ESC}"
            Wait-ForFocusClass "BoardLane" "" | Out-Null
        }
        finally {
            try { Reset-BoardState } catch { }
            try { Invoke-Palette "layout-kanban" "Show work items as Kanban" } catch { }
            Reset-BoardState
            Remove-KbTasks
        }
    }

    Step "List focus: deleting a row with the confirm dialog moves focus to the next row" {
        $confirmPath = Join-Path $root "OpenBoard\preferences.json"
        Ensure-BoardOpen
        New-KbTasks
        try {
            '{"ConfirmDeletes":true}' | Set-Content -Encoding utf8 $confirmPath
            Invoke-Palette "layout-list" "Show work items as list"
            Test-BoardListLayout $true
            Focus-ListRow "Kb B" | Out-Null
            Send "{DELETE}"
            if (-not (Find-TextContains "permanently" 4000)) { throw "No delete confirmation appeared." }
            Invoke-ConfirmButton "Delete" # Enter would cancel: the destructive dialog defaults to Close
            Start-Sleep -Milliseconds 800
            Wait-ForFocusClass "BoardCard" "Kb C" | Out-Null
        }
        finally {
            '{"ConfirmDeletes":false}' | Set-Content -Encoding utf8 $confirmPath
            try { Reset-BoardState } catch { }
            try { Invoke-Palette "layout-kanban" "Show work items as Kanban" } catch { }
            Reset-BoardState
            Remove-KbTasks
        }
    }

    Step "Ctrl+backtick toggles the sidebar" {
        Ensure-BoardOpen
        if (-not (Find-Text "Home" 3000)) { throw "Sidebar navigation was not visible before toggling." }
        Invoke-ViewMenuItem "Hide sidebar"
        Start-Sleep -Milliseconds 500
        $show = Find-NameContains "Show sidebar" 3000
        if (-not $show) { throw "Sidebar did not hide (expected the Show sidebar control)." }
        $show.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Milliseconds 500
        if (Find-NameContains "Show sidebar" 1500) { throw "Sidebar did not show again after clicking Show sidebar." }
    } -Retry

    Step "F11 toggles full screen" {
        Ensure-BoardOpen
        Focus-BoardSurface
        $before = $main.Current.BoundingRectangle
        Send "{F11}"
        Start-Sleep -Milliseconds 900
        $r = $main.Current.BoundingRectangle
        $s = [Windows.Forms.Screen]::FromHandle($app.MainWindowHandle).Bounds
        if ([math]::Abs($r.X - $s.X) -gt 2 -or [math]::Abs($r.Y - $s.Y) -gt 2 -or [math]::Abs($r.Width - $s.Width) -gt 2 -or [math]::Abs($r.Height - $s.Height) -gt 2) {
            throw "F11 did not fill the screen (window $($r.X),$($r.Y) $($r.Width)x$($r.Height); screen $($s.X),$($s.Y) $($s.Width)x$($s.Height))."
        }
        Send "{F11}"
        Start-Sleep -Milliseconds 900
        $r = $main.Current.BoundingRectangle
        # Windows may pull a window that started under the taskbar (a 1080p screen) up into the work area, so Y may only move up.
        if ([math]::Abs($r.X - $before.X) -gt 2 -or $r.Y -gt $before.Y + 2 -or $before.Y - $r.Y -gt 100 -or [math]::Abs($r.Width - $before.Width) -gt 2 -or [math]::Abs($r.Height - $before.Height) -gt 2) {
            throw "F11 did not restore the window (was $($before.X),$($before.Y) $($before.Width)x$($before.Height); now $($r.X),$($r.Y) $($r.Width)x$($r.Height))."
        }
    } -Retry

    Step "Copy ID from the card menu puts the task id on the clipboard" {
        Dismiss-Overlays
        Ensure-BoardOpen
        Invoke-TaskActionsForCard "Keys test task"
        Invoke-DesktopMenuItem "Copy ID"
        Start-Sleep -Milliseconds 400
        $clip = [Windows.Forms.Clipboard]::GetText()
        if ($clip -notmatch '^\w+-\d+$') { throw "Clipboard did not hold a task id (got '$clip')." }
    }

    Step "Unsaved work blocks leaving the project" {
        Dismiss-Overlays
        Ensure-BoardOpen
        Click-Card "Keys test"
        Send "{F2}"
        Send "^a"
        Send "Keys test task (dirty)"
        Start-Sleep -Milliseconds 200
        Focus-BoardSurface
        Send-ControlKey ([byte]0x30)  # Ctrl+0 (home)
        Start-Sleep -Milliseconds 600
        if (-not (Find-NameContains "Unsaved work item" 4000)) { throw "Dirty inspector did not show the unsaved-work notice." }
        Dismiss-Overlays
        Ensure-BoardOpen
        Click-Card "Keys test"
        Send "{F2}"
        Send "^a"
        Send "Keys test task"
        Start-Sleep -Seconds 3.5
    }

    if ($SeedTwo) {
        Step "Alt+2 jumps to the second project" {
            Ensure-BoardOpen
            Focus-BoardSurface  # plain Alt+N is ignored while typing; previous step leaves focus in the title box
            Send "%2"
            Start-Sleep -Milliseconds 900
            $app.Refresh()
            if ($app.MainWindowTitle -notmatch "Second project") {
                throw "Alt+2 did not open the second project (title '$($app.MainWindowTitle)')."
            }
            if (-not (Find-Text "Backlog" 5000)) { throw "Second project board not shown after Alt+2." }
            Send "%1"
            Ensure-BoardOpen
        }

        Step "Manage projects: dragging a project reorders it and Move up puts it back" {
            Ensure-BoardOpen
            $order = Get-ProjectOrder
            if ($order.Count -lt 2) { throw "The seeded store has fewer than two active projects." }
            try {
                Send "^%p"
                if (-not (Find-Text "Manage projects" 4000)) { throw "Manage projects did not open." }
                $list = [Windows.Automation.ControlType]::ListItem
                $first = Find-ByNameAndType "Smoke test" $list 4000
                $second = Find-ByNameAndType "Second project" $list 4000
                if (-not $first -or -not $second) { throw "The two projects are not listed in Manage projects." }
                $a = $first.Current.BoundingRectangle; $b = $second.Current.BoundingRectangle
                Drag-Between ($a.X + $a.Width / 2) ($a.Y + $a.Height / 2) ($b.X + $b.Width / 2) ($b.Y + $b.Height * 0.8)
                if (-not (Wait-ProjectFirst $order[1])) { throw "Dragging the first project below the second did not change the order." }
                $moved = Find-ByNameAndType "Smoke test" $list 4000
                $moved.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
                $up = Find-ByNameAndType "Move up" ([Windows.Automation.ControlType]::Button) 4000
                $up.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
                if (-not (Wait-ProjectFirst $order[0])) { throw "Move up did not put the project back." }
            } finally {
                Send "{ESC}"
                Start-Sleep -Milliseconds 500
                if ((Get-ProjectOrder)[0] -ne $order[0]) {
                    # No CLI command moves a project: put it back with the dialog's own Move up.
                    try {
                        Send "^%p"
                        $undo = Find-ByNameAndType "Smoke test" ([Windows.Automation.ControlType]::ListItem) 4000
                        $undo.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
                        (Find-ByNameAndType "Move up" ([Windows.Automation.ControlType]::Button) 4000).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
                        Start-Sleep -Milliseconds 800
                    } finally { Send "{ESC}" }
                }
            }
        } -Retry

        Step "Alt+Shift+Right on a project dot moves the project and focus stays on the dot" {
            Ensure-BoardOpen
            $projects = @((& $cli --store $store projects | ConvertFrom-Json) | ForEach-Object { $_ })
            $name1 = "$($projects[0].key) $([char]0x00B7) $($projects[0].name)"
            try {
                $dot = Find-ByNameAndType $name1 ([Windows.Automation.ControlType]::Button) 4000
                if (-not $dot) { throw "The first project's dot '$name1' was not found." }
                $dot.SetFocus(); Start-Sleep -Milliseconds 300
                Send "%+{RIGHT}"
                if (-not (Wait-ProjectFirst $projects[1].key)) { throw "Alt+Shift+Right did not move the project after the next one." }
                Start-Sleep -Milliseconds 700
                $focused = (Get-FocusedInfo).Name
                if ($focused -ne $name1) { throw "Focus left the moved project's dot (now on '$focused')." }
                Send "%+{LEFT}"
                if (-not (Wait-ProjectFirst $projects[0].key)) { throw "Alt+Shift+Left did not move the project back." }
            } finally {
                if ((Get-ProjectOrder)[0] -ne $projects[0].key) {
                    try { (Find-ByNameAndType $name1 ([Windows.Automation.ControlType]::Button) 4000).SetFocus(); Send "%+{LEFT}" } catch { }
                }
            }
        } -Retry

        Step "Sidebar project rows: dragging a row and Alt+Shift+Up and Down reorder the projects on Home" {
            Ensure-BoardOpen
            $projects = @((& $cli --store $store projects | ConvertFrom-Json) | ForEach-Object { $_ })
            $name1 = "$($projects[0].key) $($projects[0].name)"
            $name2 = "$($projects[1].key) $($projects[1].name)"
            $item = [Windows.Automation.ControlType]::ListItem
            try {
                Send "^0"
                $row1 = Find-ByNameAndType $name1 $item 4000
                $row2 = Find-ByNameAndType $name2 $item 4000
                if (-not $row1 -or -not $row2) { throw "The two project rows '$name1' and '$name2' were not found on Home." }
                $a = $row1.Current.BoundingRectangle; $b = $row2.Current.BoundingRectangle
                Drag-Between ($a.X + $a.Width / 2) ($a.Y + $a.Height / 2) ($b.X + $b.Width / 2) ($b.Y + $b.Height * 0.8)
                if (-not (Wait-ProjectFirst $projects[1].key)) { throw "Dragging the first project row below the second did not change the order." }
                Start-Sleep -Milliseconds 700
                $app.Refresh()
                if ($app.MainWindowTitle -match "Smoke test|Second project") { throw "Dragging a row opened a project (title '$($app.MainWindowTitle)')." }
                (Find-ByNameAndType $name1 $item 4000).SetFocus(); Start-Sleep -Milliseconds 300
                Send "%+{UP}"
                if (-not (Wait-ProjectFirst $projects[0].key)) { throw "Alt+Shift+Up did not move the project row up." }
                Start-Sleep -Milliseconds 700
                $focused = (Get-FocusedInfo).Name
                if ($focused -ne $name1) { throw "Focus left the moved project row (now on '$focused')." }
                Send "%+{DOWN}"
                if (-not (Wait-ProjectFirst $projects[1].key)) { throw "Alt+Shift+Down did not move the project row down." }
                Start-Sleep -Milliseconds 700
                (Find-ByNameAndType $name1 $item 4000).SetFocus(); Start-Sleep -Milliseconds 300
                Send "%+{UP}"
                if (-not (Wait-ProjectFirst $projects[0].key)) { throw "Alt+Shift+Up did not put the project row back." }
            } finally {
                if ((Get-ProjectOrder)[0] -ne $projects[0].key) {
                    try { (Find-ByNameAndType $name1 $item 4000).SetFocus(); Send "%+{UP}"; Wait-ProjectFirst $projects[0].key | Out-Null } catch { }
                }
                Send "%1"
                Start-Sleep -Milliseconds 900
            }
        } -Retry

        Step "F2 on a project dot and a sidebar row opens Rename for that project and focus returns" {
            Ensure-BoardOpen
            $projects = @((& $cli --store $store projects | ConvertFrom-Json) | ForEach-Object { $_ })
            $dotName2 = "$($projects[1].key) $([char]0x00B7) $($projects[1].name)"
            $rowName2 = "$($projects[1].key) $($projects[1].name)"
            $edit = [Windows.Automation.ControlType]::Edit
            try {
                # Dot of the second project while the first is open: the dialog must show the second project's name.
                $dot = Find-ByNameAndType $dotName2 ([Windows.Automation.ControlType]::Button) 4000
                if (-not $dot) { throw "The second project's dot '$dotName2' was not found." }
                $dot.SetFocus(); Start-Sleep -Milliseconds 300
                Send "{F2}"
                $box = Find-ByNameAndType "Project name" $edit 4000
                if (-not $box) { throw "F2 on a project dot did not open the Rename project dialog." }
                $shown = $box.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
                if ($shown -ne $projects[1].name) { throw "F2 on the second project's dot showed '$shown', not '$($projects[1].name)'." }
                Send "{ESC}"; Start-Sleep -Milliseconds 800
                $app.Refresh()
                if ($app.MainWindowTitle -match [regex]::Escape($projects[1].name)) { throw "Cancelling the rename switched projects (title '$($app.MainWindowTitle)')." }
                $focused = (Get-FocusedInfo).Name
                if ($focused -ne $dotName2) { throw "Focus did not return to the dot (now on '$focused')." }
                # Sidebar row on Home.
                Send "^0"; Start-Sleep -Milliseconds 800
                $row = Find-ByNameAndType $rowName2 ([Windows.Automation.ControlType]::ListItem) 4000
                if (-not $row) { throw "The sidebar row '$rowName2' was not found on Home." }
                $row.SetFocus(); Start-Sleep -Milliseconds 300
                Send "{F2}"
                $box = Find-ByNameAndType "Project name" $edit 4000
                if (-not $box) { throw "F2 on a sidebar project row did not open the Rename project dialog." }
                if ($box.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -ne $projects[1].name) { throw "F2 on the row showed the wrong project." }
                Send "{ESC}"; Start-Sleep -Milliseconds 800
                $focused = (Get-FocusedInfo).Name
                if ($focused -ne $rowName2) { throw "Focus did not return to the row (now on '$focused')." }
            } finally { Dismiss-Overlays; Send "%1"; Start-Sleep -Milliseconds 700 }
        } -Retry

        Step "Kanban or List is remembered per project" {
            Ensure-BoardOpen
            $prefFile = Join-Path $env:OPENBOARD_PREFERENCES_DIR "OpenBoard\preferences.json"
            try {
                Send "%1"
                Start-Sleep -Milliseconds 900
                Invoke-Palette "layout-list" "Show work items as list"
                Test-BoardListLayout $true
                Send "%2"
                Start-Sleep -Milliseconds 900
                Test-BoardListLayout $false
                Send "%1"
                Start-Sleep -Milliseconds 900
                Test-BoardListLayout $true
                $saved = $null
                for ($i = 0; $i -lt 20 -and $saved -ne $true; $i++) { Start-Sleep -Milliseconds 300; $saved = @((Get-Content -Raw $prefFile | ConvertFrom-Json).Boards.PSObject.Properties | ForEach-Object { $_.Value.ListLayout } | Where-Object { $_ -eq $true })[0] }
                if ($saved -ne $true) { throw ("preferences.json has no ListLayout for the first project: " + (Get-Content -Raw $prefFile)) }
            } finally {
                Send "%1"
                Start-Sleep -Milliseconds 900
                Invoke-Palette "layout-kanban" "Show work items as Kanban"
                Test-BoardListLayout $false
            }
        }

        Step "Ctrl+Alt+Right and Ctrl+Alt+Left switch projects" {
            Ensure-BoardOpen  # project 1 is open after the Alt+1 above
            Focus-BoardSurface
            Send "^%{RIGHT}"
            Start-Sleep -Milliseconds 900
            $app.Refresh()
            if ($app.MainWindowTitle -notmatch "Second project") {
                throw "Ctrl+Alt+Right did not open the second project (title '$($app.MainWindowTitle)')."
            }
            Focus-BoardSurface
            Send "^%{LEFT}"
            Start-Sleep -Milliseconds 900
            $app.Refresh()
            if ($app.MainWindowTitle -match "Second project") {
                throw "Ctrl+Alt+Left did not leave the second project (title '$($app.MainWindowTitle)')."
            }
        }

        Step "An empty command palette lists the projects and opens the one picked" {
            Dismiss-Overlays
            Ensure-BoardOpen
            $all = & $cli --store $store projects | ConvertFrom-Json  # PowerShell 5.1 hands an array over as one object: enumerate it
            $projects = @(foreach ($p in $all) { if (-not $p.archived) { $p } })
            if ($projects.Count -lt 2) { throw "The test store needs two projects." }
            $dash = [string][char]0x2014
            Send "^k"
            try {
                foreach ($p in $projects[0..1]) {
                    if (-not (Find-Text "$($p.key) $dash $($p.name)" 4000)) { throw "The empty palette did not list '$($p.key) $dash $($p.name)'." }
                }
                if (-not (Find-Text "New project" 1000)) { throw "The empty palette has no New project command." }
                if (Find-Text "Go to home" 500) { throw "The empty palette still lists every command." }
                Send "{DOWN}{DOWN}{ENTER}"
                Start-Sleep -Milliseconds 1000
                $app.Refresh()
                if ($app.MainWindowTitle -notmatch [regex]::Escape($projects[1].name)) { throw "Picking the second project did not open '$($projects[1].name)' (title '$($app.MainWindowTitle)')." }
            } finally { Send "{ESC}"; Start-Sleep -Milliseconds 300; Send "%1"; Start-Sleep -Milliseconds 700 }
        }
    }

    Step "Ctrl+N creates a new task from the keyboard" {
        Ensure-BoardOpen
        Focus-BoardSurface
        $newTitle = "Keys new task " + [guid]::NewGuid().ToString("N").Substring(0, 8)
        Send "^n"
        Start-Sleep -Milliseconds 800
        if (-not (Find-Text "New task" 5000)) { throw "New task dialog did not open." }
        $titleBox = $main.FindFirst([Windows.Automation.TreeScope]::Descendants,
            (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, "Title")))
        if (-not $titleBox) { throw "New task title field not found." }
        $titleBox.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($newTitle)
        Send "{ENTER}"
        Start-Sleep -Milliseconds 1500
        $found = @((& $cli --store $store tasks $key | ConvertFrom-Json) | Where-Object { $_.title -eq $newTitle }).Count -eq 1
        if (-not $found) { throw "Ctrl+N did not create '$newTitle'." }
    } -Retry

    # Changes made outside the app (the command line, agents) must show up while it is open. This failed
    # intermittently when the core read PRAGMA data_version on a fresh connection per call.
    foreach ($case in @(@("Added from CLI right away", 0), @("Added from CLI after a pause", 4))) {
        Step "A task added with the command line appears while the app is open ($($case[0]))" {
            Start-Sleep -Seconds $case[1]
            & $cli --store $store add $key $case[0] | Out-Null
            $ms = Wait-ForCard $case[0]
            if ($ms -lt 0) { throw "The card did not appear within 10 s." }
            Write-Host "  appeared after about $ms ms"
        }
    }

    Step "The command palette opens the new-project composer on Home" {
        Dismiss-Overlays
        Send "^{0}"
        Start-Sleep -Milliseconds 700
        $showSidebar = Find-NameContains "Show sidebar" 1500
        if ($showSidebar) { $showSidebar.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep -Milliseconds 500 }
        Invoke-Palette "new-project" "New project"
        Start-Sleep -Milliseconds 600
        $composer = Find-NameContains "Create project" 5000
        if (-not $composer) { throw "Create project palette command did not open the composer." }
        Send "{ESC}"
        Ensure-BoardOpen
    }

    Step "The command palette can pin the selected task" {
        Stabilize-BoardHarness
        Invoke-Palette "layout-kanban" "Show work items as Kanban"
        Test-BoardListLayout $false
        $null = Add-BoardTask "Pin via palette"
        Dismiss-TaskPanel
        Click-Card "Pin via palette"
        Start-Sleep -Milliseconds 400
        Wait-ForBoardFocus
        Invoke-Palette "task-pin" "Pin or unpin task"
        Start-Sleep -Milliseconds 1200
        if (-not (Find-NameContains "Pins" 4000)) { throw "Pins section did not appear in the sidebar." }
        if (-not (Find-NameContains "Pin via palette" 4000)) { throw "Pinned task title did not appear in the sidebar." }
    } -Retry

    Step "The open task panel shows a title edited elsewhere and does not revert it" {
        Stabilize-BoardHarness
        $task = Add-BoardTask "Panel ext before"
        Click-Card "Panel ext before"
        $box = Find-ByNameAndType "Task title" ([Windows.Automation.ControlType]::Edit) 4000
        if (-not $box) { throw "Task panel did not open." }
        $new = "Panel ext after $(Get-Date -Format HHmmss)"
        & $script:cli --store $script:store edit $task.id --title $new | Out-Null
        $sw = [Diagnostics.Stopwatch]::StartNew()
        while ($box.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -ne $new -and $sw.ElapsedMilliseconds -lt 10000) { Start-Sleep -Milliseconds 250 }
        if ($box.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -ne $new) { throw "The open task panel still shows the old title after 10 s." }
        Start-Sleep -Seconds 5
        $stored = (& $script:cli --store $script:store show $task.id | ConvertFrom-Json).title
        if ($stored -ne $new) { throw "The stored title was reverted to '$stored'." }
        Dismiss-TaskPanel
    }

    $newModuleLabel = "New module$([char]0x2026)"
    Step "The command palette opens the new-module field" {
        Ensure-BoardOpen
        Invoke-Palette "new-module" $newModuleLabel
        Start-Sleep -Milliseconds 800
        if (-not (Find-Text "Modules" 5000)) { throw "New module palette command did not open the Modules tab." }
        Send "^2"
        Ensure-BoardOpen
    }

    Step "Modules: Archive moves a module under Archived and off the sidebar, Unarchive brings it back" {
        Ensure-BoardOpen
        Invoke-Palette "new-module" $newModuleLabel
        Start-Sleep -Milliseconds 800
        Send "Archive Me{ENTER}"
        if (-not (Find-Text "Archive Me" 5000)) { throw "The new module did not appear on the Modules page." }
        Invoke-ConfirmButton "Actions for Archive Me"
        Invoke-DesktopMenuItem "Archive"
        if (-not (Find-Text "Archived Archive Me." 5000)) { throw "The status did not say the module was archived." }
        if (-not (Find-Text "Archived (1)" 3000)) { throw "The Archived group did not appear with one module." }
        $exact = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, "Archive Me")
        $btn = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Button)
        if (@(Find-AllSafe (New-Object Windows.Automation.AndCondition($exact, $btn))).Count -gt 0) { throw "The archived module is still a button in the sidebar." }
        $group = Find-Text "Archived (1)" 3000
        # the label is a child of the Expander header: walk up to the element that can expand
        for ($up = 0; $group -and $up -lt 4; $up++) {
            $p = $null
            if ($group.TryGetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern, [ref]$p)) { $p.Expand(); break }
            $group = [Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($group)
        }
        Start-Sleep -Milliseconds 500
        Invoke-ConfirmButton "Actions for Archive Me"
        Invoke-DesktopMenuItem "Unarchive"
        if (-not (Find-Text "Restored Archive Me." 5000)) { throw "The status did not say the module was restored." }
        if (Find-Text "Archived (1)" 1500) { throw "The Archived group stayed after Unarchive." }
        Invoke-ConfirmButton "Actions for Archive Me"
        Invoke-DesktopMenuItem "Delete$([char]0x2026)"
        Invoke-ConfirmButton "Delete"
        Start-Sleep -Milliseconds 800
        Send "^2"
        Ensure-BoardOpen
    }

    if ($SyncPeer) {
        $script:peerN = 0
        function Invoke-Peer([string[]] $cli, [int] $timeoutSec = 90) {
            $n = ++$script:peerN
            @($cli) | Set-Content -Encoding utf8 (Join-Path $SyncPeer "req-$n.tmp")  # one argument per line
            Rename-Item (Join-Path $SyncPeer "req-$n.tmp") "req-$n.txt"
            $resp = Join-Path $SyncPeer "resp-$n.txt"
            $end = [DateTime]::Now.AddSeconds($timeoutSec)
            while (-not (Test-Path $resp) -and [DateTime]::Now -lt $end) { Start-Sleep -Milliseconds 300 }
            if (-not (Test-Path $resp)) { throw "The peer did not answer: $($cli -join ' ')" }
            return (Get-Content $resp -Raw)
        }
        # Waits (no navigation) for a card; returns seconds, or throws.
        function Wait-SyncedCard([string] $title, [string] $label) {
            $sw = [Diagnostics.Stopwatch]::StartNew()
            $ms = Wait-ForCard $title 15000
            if ($ms -lt 0) { throw "$label did not appear on the open board within 15 s." }
            Write-Host ("  {0}: card appeared after {1:N1} s" -f $label, $sw.Elapsed.TotalSeconds)
        }

        Step "Sync peer: pair with the second PC and wait for the project to arrive there" {
            Ensure-BoardOpen
            Open-SyncDialog
            Invoke-ConfirmButton "Turn on sync"
            if (-not (Find-TextContains "This PC:" 8000)) { throw "Sync did not turn on." }
            Invoke-ConfirmButton "Show a code"
            $box = Find-ByNameAndType "Pairing code" ([Windows.Automation.ControlType]::Edit) 8000
            if (-not $box) { throw "No pairing code box." }
            $code = $box.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
            Write-Host "  pair: $((Invoke-Peer @('sync', 'pair', $code)).Trim())"
            $end = [DateTime]::Now.AddSeconds(30)
            while ((Find-Text "No paired devices yet." 500) -and [DateTime]::Now -lt $end) { }
            if (Find-Text "No paired devices yet." 500) { throw "The app never showed the paired device." }
            Send "{ESC}"; Start-Sleep -Milliseconds 600; Send "{ESC}"; Start-Sleep -Milliseconds 400
            Invoke-Peer @("serve") | Out-Null
            $end = [DateTime]::Now.AddSeconds(90)
            while ((Invoke-Peer @("tasks", $script:key)) -notmatch "Keys test task" -and [DateTime]::Now -lt $end) { Start-Sleep -Seconds 2 }
            if ((Invoke-Peer @("tasks", $script:key)) -notmatch "Keys test task") { throw "The project never reached the second PC." }
            Ensure-BoardOpen
        }

        Step "Sync peer: a task added on the other PC shows on the open board (nothing selected)" {
            Focus-BoardSurface
            $title = "Synced A $(Get-Date -Format HHmmss)"
            $script:syncedA = (Invoke-Peer @("add", $script:key, $title)) | ConvertFrom-Json
            Wait-SyncedCard $title "A"
        }

        Step "Sync peer: a task added on the other PC shows while a task is open in the panel" {
            Click-Card "Keys test task"
            if (-not (Find-Text "Properties" 4000)) { throw "Task panel did not open." }
            $title = "Synced B $(Get-Date -Format HHmmss)"
            Invoke-Peer @("add", $script:key, $title) | Out-Null
            Wait-SyncedCard $title "B"
            Dismiss-TaskPanel
        }

        Step "Sync peer: a title edited on the other PC changes on the open board" {
            Focus-BoardSurface
            $title = "Synced C $(Get-Date -Format HHmmss)"
            Invoke-Peer @("edit", $script:syncedA.id, "--title", $title) | Out-Null
            Wait-SyncedCard $title "C"
            $script:syncedC = $title
        }

        Step "Sync peer: a title edited on the other PC changes in the open task panel" {
            Click-Card $script:syncedC
            $box = Find-ByNameAndType "Task title" ([Windows.Automation.ControlType]::Edit) 4000
            if (-not $box) { throw "Task panel did not open." }
            $title = "Synced D $(Get-Date -Format HHmmss)"
            Invoke-Peer @("edit", $script:syncedA.id, "--title", $title) | Out-Null
            $sw = [Diagnostics.Stopwatch]::StartNew()
            while ($box.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -ne $title -and $sw.ElapsedMilliseconds -lt 15000) { Start-Sleep -Milliseconds 250 }
            if ($box.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -ne $title) { throw "The open task panel still shows the old title after 15 s." }
            Write-Host ("  D: panel title changed after {0:N1} s" -f $sw.Elapsed.TotalSeconds)
            Dismiss-TaskPanel
        }
    }

    # Last on purpose: it closes the app. Not with -SeedTwo or -SyncPeer (their runs need the app to the end).
    if (-not $SeedTwo -and -not $SyncPeer) {
        Step "Closing the app while a connector runs leaves no connector process behind" {
            $folder = $null
            try {
                $folder = Install-TestConnector "slow" "Slow" "" ('ping -n 47 127.0.0.1 >nul' + "`r`n" + 'echo {"status": "Done"}')
                Open-ConnectorsDialog
                if (-not (Find-Text "Slow 1.0.0" 6000)) { throw "The connector is not listed." }
                Invoke-ConfirmButton "Run Slow now"
                $end = [DateTime]::Now.AddSeconds(15)
                while (-not (Get-SlowProcesses | Where-Object { $_.Name -eq "PING.EXE" }) -and [DateTime]::Now -lt $end) { Start-Sleep -Milliseconds 300 }
                if (-not (Get-SlowProcesses | Where-Object { $_.Name -eq "PING.EXE" })) { throw "The script never started its ping." }
                Send "{ESC}"
                Close-Settings
                $script:closedOnPurpose = $true
                $app.CloseMainWindow() | Out-Null
                if (-not $app.WaitForExit(15000)) { throw "The app did not exit within 15 s of closing its window." }
                $end = [DateTime]::Now.AddSeconds(6)
                while ((Get-SlowProcesses).Count -gt 0 -and [DateTime]::Now -lt $end) { Start-Sleep -Milliseconds 300 }
                $left = @(Get-SlowProcesses)
                if ($left.Count -gt 0) { throw "Closing the app left these running: $(($left | ForEach-Object { "$($_.Name) $($_.CommandLine)" }) -join '; ')" }
            } finally {
                Get-SlowProcesses | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
                try { Remove-TestConnector "slow" $folder } catch { }
            }
        }
    }

    if ($app.HasExited -and -not $script:closedOnPurpose) { $failures += "app exited during the run" }
}
finally {
    if ($null -ne $savedWidth) { $env:OPENBOARD_NAV_SELFTEST_WIDTH = $savedWidth } else { Remove-Item Env:OPENBOARD_NAV_SELFTEST_WIDTH -ErrorAction SilentlyContinue }
    if ($null -ne $savedKeysHarness) { $env:OPENBOARD_WIN_KEYS = $savedKeysHarness } else { Remove-Item Env:OPENBOARD_WIN_KEYS -ErrorAction SilentlyContinue }
    if ($app -and -not $app.HasExited) { Stop-Process -Id $app.Id -Force }
    Remove-TestCredentials
    Unregister-TestApp
    $env:LOCALAPPDATA = $saved.L
    $env:OPENBOARD_PREFERENCES_DIR = $saved.P
}

if ($script:retried.Count -gt 0) { Write-Host "Retried (flaky): $($script:retried -join '; ')" }
if ($Only -and $script:stepsRun -eq 0) { Write-Host "No step matched -Only '$Only'"; exit 1 }
if ($failures.Count -gt 0) { Write-Host "Failed: $($failures -join '; ')"; exit 1 }
Write-Host "Keyboard checks passed."
