param([string]$BrowserVmName = 'Win 11 Dev VM', [string]$DesktopVmName = 'Win 11 Dev VM 2')
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$taskId = [guid]::NewGuid().ToString('N')
$testDir = "C:\ob-webtest-$taskId"
$stage = Join-Path $env:TEMP "ob-web-stage-$taskId"
$zip = Join-Path $env:TEMP "ob-web-stage-$taskId.zip"
$browserTask = "OpenBoardWebBrowser-$taskId"
$desktopTask = "OpenBoardWebDesktop-$taskId"
$firewall = "OpenBoard web test $taskId"
$credential = Import-Clixml (Join-Path $env:LOCALAPPDATA 'OpenBoard-dev\vm-cred.xml')
$browserVm = $null
$desktopVm = $null
function New-Code([string]$seed) {
    $alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567'
    $bits = ''
    foreach ($ch in $seed.ToCharArray()) { $bits += [Convert]::ToString($alphabet.IndexOf($ch), 2).PadLeft(5, '0') }
    $bytes = New-Object 'System.Collections.Generic.List[byte]'
    for ($i = 0; $i + 8 -le $bits.Length; $i += 8) { $bytes.Add([Convert]::ToByte($bits.Substring($i, 8), 2)) }
    $step = [long][Math]::Floor([DateTimeOffset]::UtcNow.ToUnixTimeSeconds() / 30) + 1
    $counter = [BitConverter]::GetBytes($step); if ([BitConverter]::IsLittleEndian) { [Array]::Reverse($counter) }
    $hmac = [System.Security.Cryptography.HMACSHA1]::new($bytes.ToArray())
    try { $hash = $hmac.ComputeHash($counter) } finally { $hmac.Dispose() }
    $offset = $hash[19] -band 15
    $value = (([int]$hash[$offset] -band 127) -shl 24) -bor ([int]$hash[$offset+1] -shl 16) -bor ([int]$hash[$offset+2] -shl 8) -bor [int]$hash[$offset+3]
    return ('{0:D6}' -f ($value % 1000000))
}
function Wait-GuestFile($session, [string]$path, [int]$seconds) {
    $until = (Get-Date).AddSeconds($seconds)
    do {
        if (Invoke-Command -Session $session -ArgumentList $path -ScriptBlock { param($p) Test-Path -LiteralPath $p }) { return }
        Start-Sleep -Milliseconds 400
    } while ((Get-Date) -lt $until)
    throw "Timed out waiting for $([IO.Path]::GetFileName($path))."
}
try {
    $browserVm = New-PSSession -VMName $BrowserVmName -Credential $credential
    $desktopVm = New-PSSession -VMName $DesktopVmName -Credential $credential
    $browserIp = Invoke-Command -Session $browserVm { (Get-NetIPAddress -AddressFamily IPv4 | Where-Object { $_.IPAddress -notlike '169.254*' -and $_.IPAddress -ne '127.0.0.1' } | Select-Object -First 1 -ExpandProperty IPAddress) }
    $desktopIp = Invoke-Command -Session $desktopVm { (Get-NetIPAddress -AddressFamily IPv4 | Where-Object { $_.IPAddress -notlike '169.254*' -and $_.IPAddress -ne '127.0.0.1' } | Select-Object -First 1 -ExpandProperty IPAddress) }
    if (-not $browserIp -or -not $desktopIp) { throw 'Both VMs need IPv4 addresses.' }
    foreach ($entry in @(@($browserVm, 18787, 18791), @($desktopVm, 18792))) {
        $occupied = Invoke-Command -Session $entry[0] -ArgumentList (, [int[]]$entry[1..($entry.Count-1)]) -ScriptBlock { param($ports) @(Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue | Where-Object { $_.LocalPort -in $ports }).Count }
        if ($occupied) { throw 'A test port is already in use.' }
    }
    New-Item -ItemType Directory -Path $stage | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $stage 'node_modules') | Out-Null
    Copy-Item -LiteralPath (Get-Command node.exe).Source -Destination (Join-Path $stage 'node.exe')
    Copy-Item -LiteralPath '..\..\core\target\debug\openboard.exe' -Destination $stage
    Copy-Item -LiteralPath 'dist' -Destination $stage -Recurse
    foreach ($module in @('playwright', 'playwright-core')) { Copy-Item -LiteralPath "node_modules\$module" -Destination (Join-Path $stage 'node_modules') -Recurse }
    Copy-Item -Path 'two-vm-*.ps1', 'two-vm-*.mjs' -Destination $stage
    Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -CompressionLevel Fastest
    foreach ($session in @($browserVm, $desktopVm)) {
        Invoke-Command -Session $session -ArgumentList $testDir -ScriptBlock { param($d) if (Test-Path -LiteralPath $d) { throw 'Test directory already exists.' }; New-Item -ItemType Directory -Path $d | Out-Null }
        Copy-Item -LiteralPath $zip -Destination "$testDir\stage.zip" -ToSession $session
        Invoke-Command -Session $session -ArgumentList $testDir -ScriptBlock { param($d) Expand-Archive -LiteralPath "$d\stage.zip" -DestinationPath $d; Remove-Item -LiteralPath "$d\stage.zip" }
    }
    Invoke-Command -Session $browserVm -ArgumentList $testDir, $desktopIp, $firewall, $browserTask -ScriptBlock {
        param($d, $ip, $rule, $name)
        New-NetFirewallRule -DisplayName $rule -Direction Inbound -Action Allow -Protocol TCP -LocalPort 18791 -RemoteAddress $ip -Program "$d\node.exe" | Out-Null
        $action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -ExecutionPolicy Bypass -File $d\two-vm-browser-run.ps1 -TestDir $d -DesktopIp $ip" -WorkingDirectory $d
        $principal = New-ScheduledTaskPrincipal -UserId (whoami) -LogonType Interactive -RunLevel Limited
        Register-ScheduledTask -TaskName $name -Action $action -Principal $principal -Force | Out-Null
        Start-ScheduledTask -TaskName $name
    }
    Wait-GuestFile $browserVm "$testDir\browser-ready.txt" 120
    $seed = Invoke-Command -Session $browserVm -ArgumentList $testDir -ScriptBlock { param($d) (Get-Content -LiteralPath "$d\seed.txt" -Raw).Trim() }
    $code = New-Code $seed
    Invoke-Command -Session $desktopVm -ArgumentList $testDir, $code, $browserIp, $desktopTask -ScriptBlock {
        param($d, $code, $ip, $name)
        Set-Content -LiteralPath "$d\code.txt" -Value $code
        $action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -ExecutionPolicy Bypass -File $d\two-vm-desktop.ps1 -TestDir $d -BrowserIp $ip" -WorkingDirectory $d
        $principal = New-ScheduledTaskPrincipal -UserId (whoami) -LogonType Interactive -RunLevel Limited
        Register-ScheduledTask -TaskName $name -Action $action -Principal $principal -Force | Out-Null
        Start-ScheduledTask -TaskName $name
    }
    Wait-GuestFile $desktopVm "$testDir\desktop-exit.txt" 180
    $desktop = Invoke-Command -Session $desktopVm -ArgumentList $testDir -ScriptBlock { param($d) @{ exit = [int](Get-Content "$d\desktop-exit.txt"); result = (Get-Content "$d\desktop-result.txt" -Raw); sent = if (Test-Path "$d\desktop-sent.txt") { [long](Get-Content "$d\desktop-sent.txt") }; received = if (Test-Path "$d\desktop-received.txt") { [long](Get-Content "$d\desktop-received.txt") } } }
    if ($desktop.exit -ne 0) { throw "Desktop test failed: $($desktop.result)" }
    Invoke-Command -Session $browserVm -ArgumentList $testDir -ScriptBlock { param($d) Set-Content -LiteralPath "$d\desktop-checked.txt" -Value 'done' }
    Wait-GuestFile $browserVm "$testDir\browser-exit.txt" 30
    $browser = Invoke-Command -Session $browserVm -ArgumentList $testDir -ScriptBlock { param($d) @{ exit = [int](Get-Content "$d\browser-exit.txt"); result = (Get-Content "$d\browser.log" -Raw); sent = [long](Get-Content "$d\browser-sent.txt"); received = [long](Get-Content "$d\browser-received.txt") } }
    if ($browser.exit -ne 0) { throw "Browser test failed: $($browser.result)" }
    Write-Host $desktop.result.Trim()
    Write-Host $browser.result.Trim()
    Write-Host "Approximate VM-clock delivery times: desktop to browser $($browser.received - $desktop.sent) ms; browser to desktop $($desktop.received - $browser.sent) ms."
} catch {
    $message = $_.Exception.Message
    foreach ($entry in @(@($browserVm, 'browser.log'), @($desktopVm, 'desktop-result.txt'))) {
        if (-not $entry[0]) { continue }
        $log = Invoke-Command -Session $entry[0] -ArgumentList $testDir, $entry[1] -ScriptBlock { param($d, $name) if (Test-Path -LiteralPath "$d\$name") { Get-Content -LiteralPath "$d\$name" -Raw } } -ErrorAction SilentlyContinue
        if ($log) { Write-Host "$($entry[1]): $log" }
    }
    throw $message
} finally {
    foreach ($pair in @(@($browserVm, $browserTask), @($desktopVm, $desktopTask))) {
        if (-not $pair[0]) { continue }
        Invoke-Command -Session $pair[0] -ArgumentList $testDir, $pair[1], $firewall -ScriptBlock {
            param($d, $name, $rule)
            Stop-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue
            Unregister-ScheduledTask -TaskName $name -Confirm:$false -ErrorAction SilentlyContinue
            Get-NetFirewallRule -DisplayName $rule -ErrorAction SilentlyContinue | Remove-NetFirewallRule
            Get-CimInstance Win32_Process | Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith("$d\", [StringComparison]::OrdinalIgnoreCase) } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
            Add-Type -Namespace ObWebTest -Name Cred -MemberDefinition '[DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern bool CredDeleteW(string target, int type, int flags);' -ErrorAction SilentlyContinue
            foreach ($line in @(cmdkey /list)) { if ($line -match 'Target:\s*LegacyGeneric:target=(.+OpenBoard sync)\s*$' -and $Matches[1].Contains($d)) { [void][ObWebTest.Cred]::CredDeleteW($Matches[1], 1, 0) } }
            if ($d -match '^C:\\ob-webtest-[0-9a-f]{32}$' -and (Test-Path -LiteralPath $d)) {
                $resolved = (Resolve-Path -LiteralPath $d).Path
                if ($resolved -eq $d) { Remove-Item -LiteralPath $resolved -Recurse -Force -ErrorAction SilentlyContinue }
            }
        } -ErrorAction SilentlyContinue
    }
    @($browserVm, $desktopVm) | Where-Object { $_ } | Remove-PSSession
    if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
    if ((Split-Path $stage -Parent) -eq $env:TEMP -and (Split-Path $stage -Leaf) -eq "ob-web-stage-$taskId" -and (Test-Path -LiteralPath $stage)) {
        $resolved = (Resolve-Path -LiteralPath $stage).Path
        if ($resolved -eq $stage) { Remove-Item -LiteralPath $resolved -Recurse -Force }
    }
}
