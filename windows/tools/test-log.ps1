# Shared by win-keys.ps1 and win-installers.ps1 (dot-source it): timing, a result line and one JSON record per finished step.
#
# The line stays "PASS name" / "FAIL name" + indented message (the host scripts match those prefixes); the timing is only
# a suffix at the END of the line. When OPENBOARD_TEST_STEPS names a file (sandbox-guest.ps1 sets it), each step also
# appends one JSON line there, which test-vm.ps1 reads while the suite runs.

$script:StepNo = 0
$script:StepSkipped = $null

function Get-StepSuffix([long] $ms, [DateTime] $finished = (Get-Date)) {
    " [{0:0.0} s @{1:HH:mm:ss}]" -f ($ms / 1000), $finished
}

# Appends one record. Never throws: logging must not fail a test. The host may be reading the file, so retry a few times.
function Write-StepRecord([string] $name, [string] $status, [DateTime] $started, [long] $ms, [bool] $retried = $false,
                          [string] $retryReason, [string] $err, [string] $at, [string] $diag) {
    $path = $env:OPENBOARD_TEST_STEPS
    if (-not $path) { return }
    try {
        $script:StepNo++
        $line = ConvertTo-Json -Compress -InputObject ([ordered]@{
            suite = ([IO.Path]::GetFileName($path) -replace '\.steps\.jsonl$', ''); n = $script:StepNo; name = $name; status = $status
            started = $started.ToString("s"); ms = $ms; retried = $retried
            retryReason = $(if ($retryReason) { $retryReason } else { $null }); error = $(if ($err) { $err } else { $null })
            at = $(if ($at) { $at } else { $null }); diag = $(if ($diag) { $diag } else { $null })
        })
        for ($i = 0; $i -lt 3; $i++) {
            try { [IO.File]::AppendAllText($path, "$line`n", (New-Object Text.UTF8Encoding($false))); return } catch { Start-Sleep -Milliseconds 100 }
        }
    } catch { }
}

# A step that cannot run here: prints the usual "  SKIP: ..." line and records the step as SKIP (the line stays "PASS name").
function Skip-Step([string] $reason) {
    Write-Host "  SKIP: $reason"
    $script:StepSkipped = $reason
}

# Prints the result line (+ indented message and where it failed) and writes the record. $failure is the ErrorRecord, or $null for a pass.
function Complete-Step([string] $name, [DateTime] $started, [Diagnostics.Stopwatch] $watch, $failure, [bool] $retried = $false,
                       [string] $retryReason, [string] $diag) {
    $ms = $watch.ElapsedMilliseconds
    $suffix = Get-StepSuffix $ms
    if (-not $failure) {
        $tag = $(if ($retried) { " (retried)" } else { "" })
        $status = $(if ($script:StepSkipped) { "SKIP" } else { "PASS" })
        Write-Host "PASS $name$tag$suffix"
        Write-StepRecord $name $status $started $ms $retried $retryReason $null $null $null
        return
    }
    $msg = $failure.Exception.Message
    $at = ""
    $first = @("$($failure.ScriptStackTrace)" -split "`r?`n" | Where-Object { $_ })[0]
    if ($first -match '^at (.+?), (.+?): line (\d+)') { $at = "at $($Matches[1]), $([IO.Path]::GetFileName($Matches[2])): line $($Matches[3])" }
    elseif ($first) { $at = $first.Trim() }
    $where = (@($at, $diag) | Where-Object { $_ }) -join " | "
    Write-Host "FAIL $name$suffix`n  $msg"
    if ($where) { Write-Host "  $where" }
    Write-StepRecord $name "FAIL" $started $ms $retried $retryReason $msg $at $diag
}

# What the screen looked like when a step failed: fail-N.png and fail-N.txt in $dir. Every section has its own try/catch, so
# one broken probe loses only that section. Returns "fail-N.png/.txt | foreground: <process>" for the result line. Never throws.
$script:CrashLogStamp = $null
function Save-FailureContext([string] $dir, [int] $n, [string] $step, $failure) {
    $text = New-Object Collections.Generic.List[string]
    $foreground = "?"
    $text.Add("Time: $((Get-Date).ToString('s'))"); $text.Add("Step: $step")
    try { $text.Add("Error: $($failure.Exception.Message)"); $text.Add("Stack:"); $text.Add("$($failure.ScriptStackTrace)") } catch { $text.Add("Error: (unavailable)") }
    try {
        Add-Type -AssemblyName System.Windows.Forms, System.Drawing
        $b = [Windows.Forms.Screen]::PrimaryScreen.Bounds
        $bmp = New-Object Drawing.Bitmap($b.Width, $b.Height)
        $g = [Drawing.Graphics]::FromImage($bmp)
        $g.CopyFromScreen($b.Location, [Drawing.Point]::Empty, $b.Size)
        $bmp.Save((Join-Path $dir "fail-$n.png"))
        $g.Dispose(); $bmp.Dispose()
    } catch { $text.Add("Screenshot failed: $($_.Exception.Message)") }
    try {
        if (-not ('ObLog.Win' -as [type])) {
            Add-Type -Namespace ObLog -Name Win -MemberDefinition @'
public delegate bool EnumProc(IntPtr h, IntPtr l);
[System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
[System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
[System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
[System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern int GetWindowText(IntPtr h, System.Text.StringBuilder s, int n);
[System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
[System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
static string Describe(IntPtr h) {
    var t = new System.Text.StringBuilder(256); var c = new System.Text.StringBuilder(256);
    GetWindowText(h, t, 256); GetClassName(h, c, 256);
    uint pid; GetWindowThreadProcessId(h, out pid);
    return pid + "|" + c + "|" + t;
}
public static string Foreground() { return Describe(GetForegroundWindow()); }
public static string[] TopLevel() {
    var l = new System.Collections.Generic.List<string>();
    EnumWindows((h, p) => { if (IsWindowVisible(h)) l.Add(Describe(h)); return true; }, IntPtr.Zero);
    return l.ToArray();
}
'@
        }
        $describe = {
            param($raw)
            $f = $raw -split "\|", 3
            $proc = (Get-Process -Id ([int]$f[0]) -ErrorAction SilentlyContinue).ProcessName
            "$proc (pid $($f[0])) class '$($f[1])' title '$($f[2])'"
        }
        $fg = & $describe ([ObLog.Win]::Foreground())
        $foreground = ($fg -split " ")[0]
        $text.Add(""); $text.Add("Foreground window: $fg"); $text.Add("Top-level windows (up to 20):")
        [ObLog.Win]::TopLevel() | Select-Object -First 20 | ForEach-Object { $text.Add("  " + (& $describe $_)) }
    } catch { $text.Add("Window list failed: $($_.Exception.Message)") }
    try {
        if ($script:main) {
            $text.Add(""); $text.Add("App window children (UI Automation, up to 30):")
            $kids = $script:main.FindAll([Windows.Automation.TreeScope]::Children, [Windows.Automation.Condition]::TrueCondition)
            $i = 0
            foreach ($k in $kids) { if ($i++ -ge 30) { break }; $text.Add("  $($k.Current.ControlType.ProgrammaticName) '$($k.Current.Name)'") }
        }
    } catch { $text.Add("UI Automation failed: $($_.Exception.Message)") }
    try {
        $crash = Join-Path ([IO.Path]::GetTempPath()) "OpenBoard-win-crash.log"
        if (Test-Path $crash) {
            $stamp = (Get-Item $crash).LastWriteTimeUtc.Ticks
            if ($stamp -ne $script:CrashLogStamp) {
                $script:CrashLogStamp = $stamp
                $text.Add(""); $text.Add("OpenBoard-win-crash.log (last 20 lines, changed since the last failure):")
                Get-Content $crash -Tail 20 | ForEach-Object { $text.Add("  $_") }
            }
        }
    } catch { $text.Add("Crash log failed: $($_.Exception.Message)") }
    try {
        $os = Get-CimInstance Win32_OperatingSystem
        $cpu = (Get-CimInstance Win32_Processor | Measure-Object LoadPercentage -Average).Average
        $text.Add(""); $text.Add("Guest: CPU $cpu %, free memory $([int]($os.FreePhysicalMemory / 1024)) MB. Top 5 processes by CPU time:")
        Get-Process | Sort-Object CPU -Descending | Select-Object -First 5 | ForEach-Object { $text.Add("  $($_.ProcessName) pid $($_.Id) cpu $([int]$_.CPU) s, $([int]($_.WorkingSet64 / 1MB)) MB") }
    } catch { $text.Add("Guest load failed: $($_.Exception.Message)") }
    try { [IO.File]::WriteAllText((Join-Path $dir "fail-$n.txt"), ($text -join "`r`n") + "`r`n", (New-Object Text.UTF8Encoding($false))) } catch { }
    "fail-$n.png/.txt | foreground: $foreground"
}
