# Runs the app tests in the Hyper-V VM "Win 11 Dev VM": a fixed 1920x1080 screen, a clean Windows, and your desktop stays free.
#
#   .\tools\test-vm.ps1 [-Tests smoke,keys,narrow,seedtwo,corrupt,mcp,installers] [-Only "step|step"] [-Debug] [-NoRestore] [-VmName name]
#
# Build first (.\build.ps1, or -Debug); `installers` also needs .\package.ps1 -Version x.y.z -Installer -Msi.
# Needs: Hyper-V Administrators membership, a signed-in desktop in the VM, and the account saved with
#   Get-Credential | Export-Clixml "$env:LOCALAPPDATA\OpenBoard-dev\vm-cred.xml"
# Before each run the VM goes back to its checkpoint "clean" (take it with the VM idle and signed in, .NET SDK installed).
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

function Wait-Guest {
    for ($i = 0; $i -lt 90; $i++) {
        try { if (Invoke-Command -VMName $VmName -Credential $cred -ScriptBlock { (query user 2>&1 | Out-String) -match "Active" } -ErrorAction Stop) { return } } catch { }
        Start-Sleep -Seconds 2
    }
    throw "The VM's desktop is not signed in (3 minutes). Sign in inside the VM, or set up automatic sign-in."
}

if (-not $NoRestore) {
    if (Get-VMSnapshot -VMName $VmName -Name $Checkpoint -ErrorAction SilentlyContinue) {
        Write-Host "Restoring checkpoint '$Checkpoint'..."
        Restore-VMSnapshot -VMName $VmName -Name $Checkpoint -Confirm:$false
    } else { Write-Host "No checkpoint '$Checkpoint': running on the VM as it is." }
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
Write-Host "Copying the build into the VM..."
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
    function Invoke-OnDesktop([string]$arguments) {
        $debugArg = if ($Debug) { " -Debug" } else { "" }
        if ($Only) { $debugArg += " -Only `"$Only`"" }
        Invoke-Command -Session $session -ScriptBlock {
            param($arguments)
            $user = (whoami)
            $action = New-ScheduledTaskAction -Execute "powershell.exe" -Argument "-NoProfile -ExecutionPolicy Bypass -File C:\ob\src\tools\sandbox-guest.ps1 $arguments"
            $principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel $(if ($arguments -like "*installers*") { "Highest" } else { "Limited" })  # elevated has no Credential Manager (sync keys fail with NO_SUCH_LOGON_SESSION)
            Register-ScheduledTask -TaskName "OpenBoardTest" -Action $action -Principal $principal -Force | Out-Null
            Start-ScheduledTask -TaskName "OpenBoardTest"
            do { Start-Sleep -Seconds 2 } while ((Get-ScheduledTask -TaskName "OpenBoardTest").State -ne "Ready")
            $code = (Get-ScheduledTaskInfo -TaskName "OpenBoardTest").LastTaskResult
            Unregister-ScheduledTask -TaskName "OpenBoardTest" -Confirm:$false
            $code
        } -ArgumentList ($arguments + $debugArg)
    }

    if ((Invoke-OnDesktop "-Setup") -ne 0) { throw "Setup failed in the VM; see $results\setup.log" }
    foreach ($test in $Tests) {
        Write-Host "Running $test..."
        $code = Invoke-OnDesktop "-Test $test"
        Copy-Item "C:\ob-results\*" $results -FromSession $session -Recurse -Force -ErrorAction SilentlyContinue
        $log = Join-Path $results "$test.log"
        if (Test-Path $log) { Get-Content $log | Select-String -Pattern "^(PASS|FAIL|SKIP|RETRY|Retried|No step)|^\s{2}\S" | ForEach-Object { Write-Host "  $($_.Line)" } }
        if ($code -eq 0) { Write-Host "PASS $test" } else { Write-Host "FAIL $test (exit $code)"; $failed += $test }
    }
} finally {
    Invoke-Command -Session $session -ArgumentList $ruleName -ScriptBlock { param($name) Get-NetFirewallRule -DisplayName $name -ErrorAction SilentlyContinue | Remove-NetFirewallRule } -ErrorAction SilentlyContinue
    Copy-Item "C:\ob-results\*" $results -FromSession $session -Recurse -Force -ErrorAction SilentlyContinue
    Remove-PSSession $session
}

Write-Host "Logs: $results"
if ($failed.Count) { Write-Host "Failed: $($failed -join ', ')"; exit 1 }
Write-Host "All VM tests passed."
exit 0  # not robocopy's leftover exit code 1 ("files copied")
