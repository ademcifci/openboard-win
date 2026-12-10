# Two-PC sync UI test: an open board must redraw by itself when a change arrives from another PC.
#
#   .\tools\test-sync-vms.ps1 [-Vm1 "Win 11 Dev VM"] [-Vm2 "Win 11 Dev VM 2"]
#
# Deploy the build to both VMs first: .\tools\test-vm.ps1 -NoRestore -Tests smoke -VmName <each>
# VM 1 runs the app on a throwaway store (win-keys.ps1 -SyncPeer, on the signed-in desktop, not elevated).
# VM 2 runs the CLI on its own throwaway store; this script answers the app test's requests (pair, serve, add, edit) on it.
# Everything uses temp stores; the real OpenBoard stores and pairings in the VMs are not touched.
param([string]$Vm1 = "Win 11 Dev VM", [string]$Vm2 = "Win 11 Dev VM 2")

$ErrorActionPreference = "Stop"
$cred = Import-Clixml (Join-Path $env:LOCALAPPDATA "OpenBoard-dev\vm-cred.xml")
$a = New-PSSession -VMName $Vm1 -Credential $cred
$b = New-PSSession -VMName $Vm2 -Credential $cred
$exe = "C:\ob\windows\OpenBoard.Win\bin\x64\Release\net10.0-windows10.0.26100.0\win-x64\openboard.exe"  # the only path the firewall rules allow
$guid = [guid]::NewGuid().ToString("N")
$dir2 = "C:\ob-sync2\$guid"
$peer = "C:\ob-peer"
$passed = $false
# Deletes the sync keys of throwaway stores only (target like the pattern). cmdkey cannot delete \\?\ targets.
$dropKeys = {
    param($like)
    Add-Type -Namespace Ob -Name Cred -MemberDefinition '[DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern bool CredDeleteW(string target, int type, int flags);' -ErrorAction SilentlyContinue
    foreach ($line in @(cmdkey /list)) {
        if ($line -match 'Target:\s*LegacyGeneric:target=(.+OpenBoard sync)\s*$' -and $Matches[1] -like $like) { [void][Ob.Cred]::CredDeleteW($Matches[1], 1, 0) }
    }
}

try {
    Invoke-Command $b { param($dir2, $exe) New-Item -ItemType Directory $dir2 -Force | Out-Null; & $exe --store "$dir2\s.sqlite" sync enable --name vm2 2>&1 } -ArgumentList $dir2, $exe | Out-Host
    Invoke-Command $a { param($peer) New-Item -ItemType Directory $peer -Force | Out-Null; Remove-Item "$peer\*" -Force -ErrorAction SilentlyContinue } -ArgumentList $peer
    Invoke-Command $a {
        $cmd = "`$env:PATH = 'C:\Program Files\dotnet;' + `$env:PATH; & C:\ob\windows\tools\win-keys.ps1 -SyncPeer C:\ob-peer *> C:\ob-peer\run.log; exit `$LASTEXITCODE"
        $action = New-ScheduledTaskAction -Execute "powershell.exe" -Argument "-NoProfile -ExecutionPolicy Bypass -Command `"$cmd`""
        $principal = New-ScheduledTaskPrincipal -UserId (whoami) -LogonType Interactive -RunLevel Limited  # elevated has no Credential Manager
        Register-ScheduledTask -TaskName "OpenBoardSyncTest" -Action $action -Principal $principal -Force | Out-Null
        Start-ScheduledTask -TaskName "OpenBoardSyncTest"
    }
    # Answer the app test's requests until its task ends.
    do {
        Start-Sleep -Milliseconds 400
        # State as text: a remoted enum never equals "Ready", so the loop would never end.
        $state, $reqs = Invoke-Command $a { $s = "$((Get-ScheduledTask -TaskName "OpenBoardSyncTest").State)"; $s; @(Get-ChildItem C:\ob-peer -Filter "req-*.txt" | ForEach-Object { @{ n = $_.BaseName.Substring(4); argv = @(Get-Content $_.FullName); path = $_.FullName } }) }
        foreach ($r in @($reqs | Where-Object { $_ })) {
            $argv = [string[]]@($r.argv)  # one argument per line: Windows PowerShell's ConvertFrom-Json does not unroll arrays
            Write-Host "  VM2: openboard $($argv -join ' ')"
            $out = Invoke-Command $b {
                param($argv, $dir2, $exe)
                if ($argv[0] -eq "serve") {
                    Start-Process $exe -ArgumentList "--store", "$dir2\s.sqlite", "sync", "serve" -WindowStyle Hidden -RedirectStandardOutput "$dir2\serve.txt" -RedirectStandardError "$dir2\serve.err"
                    "serving"
                } else { & $exe --store "$dir2\s.sqlite" @argv 2>&1 | Out-String }
            } -ArgumentList (, $argv), $dir2, $exe
            Invoke-Command $a { param($r, $out) Remove-Item $r.path; Set-Content -Encoding utf8 "C:\ob-peer\resp-$($r.n).tmp" $out; Rename-Item "C:\ob-peer\resp-$($r.n).tmp" "resp-$($r.n).txt" } -ArgumentList $r, $out
        }
    } while ($state -ne "Ready")
    $code = Invoke-Command $a { (Get-ScheduledTaskInfo -TaskName "OpenBoardSyncTest").LastTaskResult }
    Invoke-Command $a { Get-Content C:\ob-peer\run.log } | Select-String -Pattern "^(PASS|FAIL|SKIP)|^\s{2}\S|Failed" | ForEach-Object { Write-Host $_.Line }
    $passed = ($code -eq 0)
} finally {
    Invoke-Command $a {
        Unregister-ScheduledTask -TaskName "OpenBoardSyncTest" -Confirm:$false -ErrorAction SilentlyContinue
    }
    Invoke-Command $a $dropKeys -ArgumentList "*\Temp\openboard-keys-*"  # win-keys removes its temp store, not the store's sync key
    Invoke-Command $b {
        param($dir2)
        Get-Process openboard -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "C:\ob\windows\*" } | Stop-Process -Force
        Start-Sleep 1
        Remove-Item $dir2 -Recurse -Force -ErrorAction SilentlyContinue
    } -ArgumentList $dir2
    Invoke-Command $b $dropKeys -ArgumentList "*\ob-sync2\*"
    Remove-PSSession $a, $b
}
if ($passed) { Write-Host "PASS sync-vms" } else { Write-Host "FAIL sync-vms"; exit 1 }
