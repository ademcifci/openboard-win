# Runs the app tests in the Hyper-V VM "Win 11 Dev VM": a fixed 1920x1080 screen, a clean Windows, and your desktop stays free.
#
#   .\tools\test-vm.ps1 [-Tests smoke,keys,narrow,seedtwo,corrupt,mcp,installers] [-Only "step|step"] [-Debug] [-NoRestore] [-VmName name]
#
# Build first (.\build.ps1, or -Debug); `installers` also needs .\package.ps1 -Version x.y.z -Installer -Msi.
# Needs: Hyper-V Administrators membership, a signed-in desktop in the VM, and the account saved with
#   Get-Credential | Export-Clixml "$env:LOCALAPPDATA\OpenBoard-dev\vm-cred.xml"
# Before each run the VM goes back to its checkpoint "clean" (take it with the VM idle and signed in, .NET SDK installed).
# While it runs, a background powershell.exe (about 50 MB) samples the host every 5 s into host-health.csv in the run folder.
# Unit tests (cargo, xUnit, PresetCheck, BackupCheck) stay on this PC: test-windows.ps1.
param(
    [ValidateSet("smoke", "keys", "narrow", "seedtwo", "corrupt", "mcp", "installers")]
    [string[]]$Tests = @("smoke", "keys", "narrow", "seedtwo", "corrupt", "mcp"),
    [switch]$Debug,
    [string]$Only,  # run only the keys steps whose name contains this (a|b for several)
    [switch]$NoRestore,
    [string]$VmName = "Win 11 Dev VM",
    [string]$Checkpoint = "clean"
)

$ErrorActionPreference = "Stop"
if ($Debug) { throw "Debug builds are too slow for the VM UI tests (smoke self-test times out, keys says 'Board not shown'). Build Release with .\build.ps1 and run without -Debug." }
if ($Only -and ($Tests | Where-Object { $_ -notin "keys", "narrow", "seedtwo" })) { throw "-Only works with -Tests keys, narrow and seedtwo only." }
if ($Only -and $Only.Contains('"')) { throw "-Only cannot contain a double quote." }
$windows = Split-Path $PSScriptRoot -Parent
$configuration = if ($Debug) { "Debug" } else { "Release" }
$buildRel = "OpenBoard.Win\bin\x64\$configuration"
if (-not (Test-Path (Join-Path $windows "$buildRel\net10.0-windows10.0.26100.0\win-x64\OpenBoard.Win.exe"))) { throw "Build first (.\build.ps1)." }
$credFile = Join-Path $env:LOCALAPPDATA "OpenBoard-dev\vm-cred.xml"
if (-not (Test-Path $credFile)) { throw "Save the VM account first: Get-Credential | Export-Clixml `"$credFile`"" }
$cred = Import-Clixml $credFile

$results = Join-Path ([IO.Path]::GetTempPath()) ("openboard-vm-" + (Get-Date -Format "yyyyMMdd-HHmmss"))
New-Item -ItemType Directory $results | Out-Null

# Console + live.log in the run folder; every line starts with the clock time and the time since the run started.
$clock = [Diagnostics.Stopwatch]::StartNew()
function Write-Live([string]$text) {
    $line = "[{0:HH:mm:ss} +{1:mm\:ss}] {2}" -f (Get-Date), $clock.Elapsed, $text
    Write-Host $line
    try { [IO.File]::AppendAllText((Join-Path $results "live.log"), "$line`r`n", (New-Object Text.UTF8Encoding($false))) } catch { }
}

# "of M" for the live line: the step count of the last earlier run of the same suite and -Only (vm-history.jsonl), or "?".
function Get-ExpectedSteps([string]$suite) {
    try {
        $history = Join-Path $env:LOCALAPPDATA "OpenBoard-dev\vm-history.jsonl"
        $last = Get-Content $history -ErrorAction Stop | ForEach-Object { $_ | ConvertFrom-Json } |
            Where-Object { $_.suite -eq $suite -and $_.exit -eq 0 -and "$($_.only)" -eq "$Only" } | Select-Object -Last 1
        if ($last) { return "~$(@($last.steps).Count)" }
    } catch { }
    "?"
}

# A freeze or a bugcheck leaves these behind: Kernel-Power 41 or a new kernel dump (WER 1001 is left out: this PC logs hundreds of old GPU reports a day). Returns one text line per hit since $since.
function Get-HostEvents([DateTime]$since) {
    $power = Get-WinEvent -FilterHashtable @{ LogName = "System"; ProviderName = "Microsoft-Windows-Kernel-Power"; Id = 41; StartTime = $since } -ErrorAction SilentlyContinue
    @($power) | Where-Object { $_ } | ForEach-Object { "{0:s} Kernel-Power 41: the PC restarted without a clean shutdown" -f $_.TimeCreated }
    Get-ChildItem "C:\Windows\LiveKernelReports" -Recurse -Filter *.dmp -ErrorAction SilentlyContinue | Where-Object { $_.LastWriteTime -gt $since } |
        ForEach-Object { "{0:s} kernel dump {1}" -f $_.LastWriteTime, $_.FullName }
}

# Host load every 5 s into host-health.csv (one row per append, so a freeze leaves data up to the last 5 s). CIM in a job, not Get-Counter.
function Start-HealthSampler([string]$csv, [string]$vm) {
    Start-Job -ArgumentList $csv, $vm -ScriptBlock {
        param($csv, $vm)
        [IO.File]::AppendAllText($csv, "time,cpuPct,freeMB,diskPct,vmCpuPct`r`n")
        while ($true) {
            try {
                $cpu = [int](Get-CimInstance Win32_Processor | Measure-Object LoadPercentage -Average).Average
                $free = [int]((Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory / 1024)
                $disk = [int](Get-CimInstance Win32_PerfFormattedData_PerfDisk_PhysicalDisk -Filter "Name='_Total'").PercentDiskTime
                $vmCpu = [int](Get-VM -Name $vm -ErrorAction SilentlyContinue).CPUUsage
                [IO.File]::AppendAllText($csv, ("{0:HH:mm:ss},{1},{2},{3},{4}`r`n" -f (Get-Date), $cpu, $free, [Math]::Min($disk, 100), $vmCpu))
            } catch { }
            Start-Sleep -Seconds 5
        }
    }
}

# When the last recorded run finished (or 7 days ago): anything the host logged as an unexpected shutdown since then.
$lastFinished = (Get-Date).AddDays(-7)
try {
    $lastLine = Get-Content (Join-Path $env:LOCALAPPDATA "OpenBoard-dev\vm-history.jsonl") -Tail 1 -ErrorAction Stop | ConvertFrom-Json
    if ($lastLine.finished) { $lastFinished = [DateTime]$lastLine.finished }
} catch { }
$runStarted = Get-Date
$hostEvents = @(Get-HostEvents $lastFinished)
if ($hostEvents) {
    Set-Content (Join-Path $results "host-events.txt") $hostEvents
    Write-Live "WARNING: the host logged an unexpected shutdown since the last run ($($hostEvents.Count) events, see host-events.txt)"
}

function Wait-Guest {
    for ($i = 0; $i -lt 90; $i++) {
        try { if (Invoke-Command -VMName $VmName -Credential $cred -ScriptBlock { (query user 2>&1 | Out-String) -match "Active" } -ErrorAction Stop) { return } } catch { }
        Start-Sleep -Seconds 2
    }
    throw "The VM's desktop is not signed in (3 minutes). Sign in inside the VM, or set up automatic sign-in."
}

if (-not $NoRestore) {
    if (Get-VMSnapshot -VMName $VmName -Name $Checkpoint -ErrorAction SilentlyContinue) {
        Write-Live "Restoring checkpoint '$Checkpoint'..."
        Restore-VMSnapshot -VMName $VmName -Name $Checkpoint -Confirm:$false
    } else { Write-Live "No checkpoint '$Checkpoint': running on the VM as it is." }
}
if ((Get-VM -Name $VmName).State -ne "Running") { Start-VM -Name $VmName }
Wait-Guest

# A checkpoint taken before the SDK went in still works: the missing SDK is downloaded (about a minute).
Invoke-Command -VMName $VmName -Credential $cred -ScriptBlock {
    if (Test-Path "C:\Program Files\dotnet\sdk\10.0.405") { return }
    Write-Host "Installing the .NET SDK in the VM..."
    Set-ExecutionPolicy -Scope Process Bypass -Force
    $ProgressPreference = "SilentlyContinue"
    $s = Join-Path $env:TEMP "dotnet-install.ps1"
    Invoke-WebRequest https://dot.net/v1/dotnet-install.ps1 -OutFile $s -UseBasicParsing
    & $s -Version 10.0.405 -InstallDir "C:\Program Files\dotnet" -NoPath | Out-Null
}

# Stage the source and the one build the tests use (the host's bin\ and dist\ folders are too big to copy whole).
Write-Live "Copying the build into the VM..."
$stage = Join-Path $results "stage"
robocopy $windows $stage /E /XD bin obj dist .vs /NFL /NDL /NJH /NJS /NP | Out-Null
robocopy (Join-Path $windows $buildRel) (Join-Path $stage $buildRel) /E /NFL /NDL /NJH /NJS /NP | Out-Null
if ($Tests -contains "installers") {
    $dist = Join-Path $windows "dist"
    $dir = Get-ChildItem $dist -Directory -Filter "OpenBoard-*-win-x64" | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    $msi = Get-ChildItem $dist -Filter "OpenBoard-*-win-x64.msi" | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if ($dir) { robocopy $dir.FullName (Join-Path $stage "dist\$($dir.Name)") /E /NFL /NDL /NJH /NJS /NP | Out-Null }
    New-Item -ItemType Directory -Force (Join-Path $stage "dist") | Out-Null
    if ($msi) { Copy-Item $msi.FullName (Join-Path $stage "dist") }
    Copy-Item (Join-Path $dist "OpenBoard-Setup.exe") (Join-Path $stage "dist")
}
$zip = Join-Path $results "src.zip"
Compress-Archive -Path (Join-Path $stage "*") -DestinationPath $zip -CompressionLevel Fastest
Remove-Item $stage -Recurse -Force

# One result per suite: <suite>.json in the run folder, one line in vm-history.jsonl (read by vm-flakes.ps1), a row in the final summary.
$suiteResults = @()
$exe = Join-Path $windows "$buildRel\net10.0-windows10.0.26100.0\win-x64\OpenBoard.Win.exe"
$version = (Get-Item $exe).VersionInfo.ProductVersion
$commit = (git -C $windows rev-parse --short HEAD 2>$null)
if (git -C $windows status --porcelain 2>$null) { $commit += "+dirty" }
function Save-SuiteResult([string]$suite, [int]$code, [DateTime]$started) {
    $stepsFile = Join-Path $results "$suite.steps.jsonl"
    if (Test-Path $stepsFile) {
        $steps = @(Get-Content $stepsFile | Where-Object { $_ } | ForEach-Object { $_ | ConvertFrom-Json })
    } else {
        # smoke, corrupt, mcp, setup: one step from the exit code and the first indented line after FAIL
        $log = Join-Path $results "$suite.log"
        $message = if ($code -ne 0 -and (Test-Path $log)) { (Get-Content $log | Select-String -Pattern "^\s{2}\S" | Select-Object -First 1 | ForEach-Object { $_.Line.Trim() }) } else { $null }
        $steps = @([pscustomobject]@{ suite = $suite; n = 1; name = $suite; status = $(if ($code -eq 0) { "PASS" } else { "FAIL" }); started = $started.ToString("s")
            ms = [int]((Get-Date) - $started).TotalMilliseconds; retried = $false; retryReason = $null; error = $message; at = $null; diag = $null })
    }
    $result = [ordered]@{
        run = Split-Path $results -Leaf; suite = $suite; version = $version; commit = $commit; only = $Only; vm = $VmName
        started = $started.ToString("s"); finished = (Get-Date).ToString("s"); exit = $code; hostEvents = @($hostEvents); steps = $steps
    }
    try {
        ConvertTo-Json -InputObject $result -Depth 5 | Set-Content (Join-Path $results "$suite.json") -Encoding UTF8
        $history = Join-Path $env:LOCALAPPDATA "OpenBoard-dev\vm-history.jsonl"
        New-Item -ItemType Directory -Force (Split-Path $history) | Out-Null
        [IO.File]::AppendAllText($history, (ConvertTo-Json -InputObject $result -Depth 5 -Compress) + "`n", (New-Object Text.UTF8Encoding($false)))
    } catch { Write-Live "Could not save the result of ${suite}: $($_.Exception.Message)" }
    $script:suiteResults += [pscustomobject]@{ Suite = $suite; Exit = $code; Steps = $steps; Seconds = [int]((Get-Date) - $started).TotalSeconds }
}

function Write-Summary {
    if (-not $suiteResults.Count) { return }
    Write-Host ""
    Write-Host "Summary"
    $suiteResults | ForEach-Object {
        $s = @($_.Steps)
        [pscustomobject]@{
            Suite = $_.Suite; Result = $(if ($_.Exit -eq 0) { "PASS" } else { "FAIL" })
            Pass = @($s | Where-Object { $_.status -eq "PASS" }).Count; Fail = @($s | Where-Object { $_.status -eq "FAIL" }).Count
            Skip = @($s | Where-Object { $_.status -eq "SKIP" }).Count; Retried = @($s | Where-Object { $_.retried -and $_.status -ne "FAIL" }).Count
            Time = "{0:m\:ss}" -f [TimeSpan]::FromSeconds($_.Seconds)
        }
    } | Format-Table -AutoSize | Out-String -Stream | Where-Object { $_ } | ForEach-Object { Write-Host "  $_" }
    $bad = @($suiteResults | ForEach-Object { $_.Steps } | Where-Object { $_.status -eq "FAIL" } | ForEach-Object { $_.name })
    $flaky = @($suiteResults | ForEach-Object { $_.Steps } | Where-Object { $_.retried -and $_.status -ne "FAIL" } | ForEach-Object { $_.name })
    if ($bad) { Write-Host "  Failed steps:  $($bad -join '; ')" }
    if ($flaky) { Write-Host "  Retried steps: $($flaky -join '; ')" }
    try {
        $rows = @(Import-Csv $healthCsv)
        if ($rows.Count) {
            $peak = ($rows | ForEach-Object { [int]$_.cpuPct } | Measure-Object -Maximum).Maximum
            $min = ($rows | ForEach-Object { [int]$_.freeMB } | Measure-Object -Minimum).Minimum
            Write-Host "  Host: peak CPU $peak %, min free memory $min MB, unexpected shutdowns: $($hostEvents.Count)"
        }
    } catch { }
    Write-Host "  Run folder: $results"
}

$healthCsv = Join-Path $results "host-health.csv"
$health = Start-HealthSampler $healthCsv $VmName
$session = New-PSSession -VMName $VmName -Credential $cred
$failed = @()
$ruleName = "OpenBoard temporary test $([guid]::NewGuid().ToString('N'))"
try {
    Invoke-Command -Session $session -ScriptBlock {
        Remove-Item C:\ob, C:\ob-results -Recurse -Force -ErrorAction SilentlyContinue
        New-Item -ItemType Directory C:\ob, C:\ob-results | Out-Null
    }
    Copy-Item $zip -Destination C:\ob\src.zip -ToSession $session
    Invoke-Command -Session $session -ScriptBlock { Expand-Archive C:\ob\src.zip C:\ob\src; Remove-Item C:\ob\src.zip }
    # Turning sync on raises a Windows Firewall prompt that stays on screen and steals the foreground from every later step.
    # Allow the exes up front, in both folders the tests run from (src, and the windows copy that Setup makes); the checkpoint
    # restore wipes rules added by hand, and the path changes with the TFM.
    $exeRelative = Get-ChildItem (Join-Path $windows $buildRel) -Recurse -Include OpenBoard.Win.exe, openboard.exe |
        ForEach-Object { $_.FullName.Substring($windows.Length + 1) }
    $relativeJson = ConvertTo-Json -InputObject @($exeRelative) -Compress
    Invoke-Command -Session $session -ArgumentList $relativeJson, $ruleName -ScriptBlock {
        param($json, $name)
        [string[]]$relative = ConvertFrom-Json -InputObject $json
        $names = @($relative | ForEach-Object { [IO.Path]::GetFileName($_) })
        if ($names -notcontains 'OpenBoard.Win.exe' -or $names -notcontains 'openboard.exe') { throw 'Both test executables are required.' }
        foreach ($root in "C:\ob\src", "C:\ob\windows") {
            foreach ($path in $relative) {
                if ([IO.Path]::IsPathRooted($path) -or $path.Split('\') -contains '..' -or [IO.Path]::GetFileName($path) -notin @('OpenBoard.Win.exe', 'openboard.exe')) { throw 'Invalid test executable path.' }
                New-NetFirewallRule -DisplayName $name -Direction Inbound -Action Allow -Program "$root\$path" | Out-Null
            }
        }
    }
    Remove-Item $zip

    # A remote session has no desktop to type into. A task set to run in the signed-in user's session has one.
    function Invoke-OnDesktop([string]$arguments, [string]$suite) {
        $debugArg = if ($Debug) { " -Debug" } else { "" }
        if ($Only) { $debugArg += " -Only `"$Only`"" }
        Invoke-Command -Session $session -ScriptBlock {
            param($arguments)
            $user = (whoami)
            $action = New-ScheduledTaskAction -Execute "powershell.exe" -Argument "-NoProfile -ExecutionPolicy Bypass -File C:\ob\src\tools\sandbox-guest.ps1 $arguments"
            $principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel $(if ($arguments -like "*installers*") { "Highest" } else { "Limited" })  # elevated has no Credential Manager (sync keys fail with NO_SUCH_LOGON_SESSION)
            Register-ScheduledTask -TaskName "OpenBoardTest" -Action $action -Principal $principal -Force | Out-Null
            Start-ScheduledTask -TaskName "OpenBoardTest"
        } -ArgumentList ($arguments + $debugArg)
        # Every 5 s: one round trip returns the task state (read FIRST, so the lines read after it are complete) and the new step records.
        $seen = 0
        $of = Get-ExpectedSteps $suite
        $quiet = [Diagnostics.Stopwatch]::StartNew()
        $lastStep = $null
        do {
            Start-Sleep -Seconds 5
            try {
                $poll = Invoke-Command -Session $session -ArgumentList $suite, $seen -ScriptBlock {
                    param($suite, $skip)
                    $state = "$((Get-ScheduledTask -TaskName "OpenBoardTest").State)"
                    $lines = @()
                    $file = "C:\ob-results\$suite.steps.jsonl"
                    if ($suite -and (Test-Path $file)) { try { $lines = @(Get-Content $file -ErrorAction Stop | Select-Object -Skip $skip) } catch { } }  # the guest may be appending: try again next tick
                    [pscustomobject]@{ State = $state; Lines = $lines }
                }
            } catch { Write-Live "Lost the VM session: $($_.Exception.Message)"; throw }
            foreach ($line in @($poll.Lines)) {
                try { $r = $line | ConvertFrom-Json } catch { break }  # a half-written last line: read it again next tick
                $seen++
                $note = "{0:0.0} s" -f ($r.ms / 1000)
                if ($r.retried) { $note += ", retried: $($r.retryReason)" }
                Write-Live "$suite $($r.n)/$of $($r.status) $($r.name) ($note)"
                if ($r.error) { Write-Live "    $($r.error)" }
                if ($r.at) { Write-Live "    $($r.at)$(if ($r.diag) { ' | ' + $r.diag })" }
                $quiet.Restart(); $lastStep = [Diagnostics.Stopwatch]::StartNew()
            }
            if ($quiet.Elapsed.TotalSeconds -ge 60) {
                $ago = if ($lastStep) { "last step {0:m\:ss} ago" -f $lastStep.Elapsed } else { "no step finished yet" }
                Write-Live "$suite still running, $ago"
                $quiet.Restart()
            }
        } while ($poll.State -ne "Ready")
        Invoke-Command -Session $session -ScriptBlock {
            $code = (Get-ScheduledTaskInfo -TaskName "OpenBoardTest").LastTaskResult
            Unregister-ScheduledTask -TaskName "OpenBoardTest" -Confirm:$false
            $code
        }
    }

    $setupStarted = Get-Date
    $setupCode = Invoke-OnDesktop "-Setup" ""
    Copy-Item "C:\ob-results\setup.log" $results -FromSession $session -ErrorAction SilentlyContinue
    Save-SuiteResult "setup" $setupCode $setupStarted
    if ($setupCode -ne 0) { throw "Setup failed in the VM; see $results\setup.log" }
    foreach ($test in $Tests) {
        Write-Live "Running $test..."
        $suiteStarted = Get-Date
        $code = Invoke-OnDesktop "-Test $test" $test
        Copy-Item "C:\ob-results\*" $results -FromSession $session -Recurse -Force -ErrorAction SilentlyContinue
        Save-SuiteResult $test $code $suiteStarted
        $log = Join-Path $results "$test.log"
        # Suites with step records (keys, narrow, seedtwo, installers) were shown live; the others print their result lines now.
        if (Test-Path $log) {
            $pattern = if (Test-Path (Join-Path $results "$test.steps.jsonl")) { "^(Retried|No step|Failed)" } else { "^(PASS|FAIL|SKIP|RETRY|Retried|No step)|^\s{2}\S" }
            Get-Content $log | Select-String -Pattern $pattern | ForEach-Object { Write-Host "  $($_.Line)" }
        }
        if ($code -eq 0) { Write-Host "PASS $test" } else { Write-Host "FAIL $test (exit $code)"; $failed += $test }
    }
} finally {
    Invoke-Command -Session $session -ArgumentList $ruleName -ScriptBlock { param($name) Get-NetFirewallRule -DisplayName $name -ErrorAction SilentlyContinue | Remove-NetFirewallRule } -ErrorAction SilentlyContinue
    Copy-Item "C:\ob-results\*" $results -FromSession $session -Recurse -Force -ErrorAction SilentlyContinue
    Remove-PSSession $session
    Stop-Job $health -ErrorAction SilentlyContinue; Remove-Job $health -Force -ErrorAction SilentlyContinue
    $after = @(Get-HostEvents $runStarted)
    if ($after) {
        Add-Content (Join-Path $results "host-events.txt") $after
        $hostEvents += $after
        Write-Live "WARNING: the host logged an unexpected shutdown during this run (see host-events.txt)"
    }
    Write-Summary
}

Write-Host "Logs: $results"
if ($failed.Count) { Write-Host "Failed: $($failed -join ', ')"; exit 1 }
Write-Host "All VM tests passed."
exit 0  # not robocopy's leftover exit code 1 ("files copied")
