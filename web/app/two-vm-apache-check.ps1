# Shared-hosting adapter on a real Apache + PHP (XAMPP's, copied from the host) in one VM, used from a second VM.
#
#   .\two-vm-apache-check.ps1 [-ServerVmName "Win 11 Dev VM 2"] [-BrowserVmName "Win 11 Dev VM"] [-XamppDir D:\xampp]
#
# Needs: npm run wasm && npm run build (dist), and cargo build --release --features sync-http in full/ (the binary PHP runs).
# Server VM: Apache on 8443 (HTTPS, throwaway certificate) and 127.0.0.1:8080 (plain HTTP, loopback only), sync.php and the
#   .htaccess from web/shared-hosting, the binary and store outside the web root, host-check.php, and a CLI client over loopback.
# Browser VM: headless Edge opens the web app over HTTPS from the server VM, claims the server, makes a project and syncs.
# The CLI client cannot reach the HTTPS port: it trusts only public CAs, as it should. Uses temp folders and tasks; removes them.
param(
    [string]$ServerVmName = 'Win 11 Dev VM 2',
    [string]$BrowserVmName = 'Win 11 Dev VM',
    [string]$XamppDir = 'D:\xampp',
    [string]$Dist = 'dist',
    [string]$Binary = '..\..\full\target\release\openboard.exe',
    [switch]$UiCheck # run ui-check.mjs in Edge on the browser VM against the Apache server, instead of the sync scenario
)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$taskId = [guid]::NewGuid().ToString('N')
$serverRoot = "C:\ob-apache-$taskId"
$browserDir = "C:\ob-webtest-$taskId"
$stage = Join-Path $env:TEMP "ob-apache-stage-$taskId"
$serverZip = "$stage-server.zip"
$browserZip = "$stage-browser.zip"
$serverTask = "OpenBoardApacheServer-$taskId"
$desktopTask = "OpenBoardApacheDesktop-$taskId"
$browserTask = "OpenBoardApacheBrowser-$taskId"
$firewall = "OpenBoard apache test $taskId"
$secret = 'temporary apache test secret 2026'
$credential = Import-Clixml (Join-Path $env:LOCALAPPDATA 'OpenBoard-dev\vm-cred.xml')
$serverVm = $null
$browserVm = $null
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
function Wait-GuestFile($session, [string]$path, [int]$seconds, [string]$alsoFail) {
    $until = (Get-Date).AddSeconds($seconds)
    do {
        if (Invoke-Command -Session $session -ArgumentList $path -ScriptBlock { param($p) Test-Path -LiteralPath $p }) { return }
        if ($alsoFail -and (Invoke-Command -Session $session -ArgumentList $alsoFail -ScriptBlock { param($p) Test-Path -LiteralPath $p })) {
            throw (Invoke-Command -Session $session -ArgumentList $alsoFail -ScriptBlock { param($p) Get-Content -LiteralPath $p -Raw })
        }
        Start-Sleep -Milliseconds 400
    } while ((Get-Date) -lt $until)
    throw "Timed out waiting for $([IO.Path]::GetFileName($path))."
}
function Start-GuestTask($session, [string]$name, [string]$script, [string]$arguments, [string]$workDir) {
    Invoke-Command -Session $session -ArgumentList $name, $script, $arguments, $workDir -ScriptBlock {
        param($name, $script, $arguments, $workDir)
        $action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -ExecutionPolicy Bypass -File $script $arguments" -WorkingDirectory $workDir
        $principal = New-ScheduledTaskPrincipal -UserId (whoami) -LogonType Interactive -RunLevel Limited
        Register-ScheduledTask -TaskName $name -Action $action -Principal $principal -Force | Out-Null
        Start-ScheduledTask -TaskName $name
    }
}
function Get-Ip($session) {
    Invoke-Command -Session $session { (Get-NetIPAddress -AddressFamily IPv4 | Where-Object { $_.IPAddress -notlike '169.254*' -and $_.IPAddress -ne '127.0.0.1' } | Select-Object -First 1 -ExpandProperty IPAddress) }
}
function Send-Zip($session, [string]$zip, [string]$dir) {
    Invoke-Command -Session $session -ArgumentList $dir -ScriptBlock { param($d) if (Test-Path -LiteralPath $d) { throw 'Test directory already exists.' }; New-Item -ItemType Directory -Path $d | Out-Null }
    Copy-Item -LiteralPath $zip -Destination "$dir\stage.zip" -ToSession $session
    Invoke-Command -Session $session -ArgumentList $dir -ScriptBlock { param($d) Expand-Archive -LiteralPath "$d\stage.zip" -DestinationPath $d; Remove-Item -LiteralPath "$d\stage.zip" }
}
try {
    foreach ($need in @("$XamppDir\apache\bin\httpd.exe", "$XamppDir\php\php8apache2_4.dll", $Binary, "$Dist\index.html", '..\shared-hosting\sync.php')) {
        if (-not (Test-Path -LiteralPath $need)) { throw "Missing $need" }
    }
    $serverVm = New-PSSession -VMName $ServerVmName -Credential $credential
    $browserVm = New-PSSession -VMName $BrowserVmName -Credential $credential
    $serverIp = Get-Ip $serverVm
    $browserIp = Get-Ip $browserVm
    if (-not $serverIp -or -not $browserIp) { throw 'Both VMs need IPv4 addresses.' }

    # Server files: Apache and PHP as XAMPP ships them (no Visual C++ runtime in the VM, so its three DLLs travel along).
    $s = Join-Path $stage 'server'
    New-Item -ItemType Directory -Path $s | Out-Null
    robocopy "$XamppDir\apache" "$s\apache" /E /XD manual logs /NFL /NDL /NJH /NJS /NP | Out-Null
    robocopy "$XamppDir\php" "$s\php" /E /XD docs /NFL /NDL /NJH /NJS /NP | Out-Null
    foreach ($dll in 'vcruntime140.dll', 'vcruntime140_1.dll', 'msvcp140.dll') { foreach ($d in 'apache\bin', 'php') { Copy-Item "$env:WINDIR\System32\$dll" (Join-Path $s $d) -Force } }
    robocopy $Dist "$s\htdocs" /E /NFL /NDL /NJH /NJS /NP | Out-Null
    Copy-Item '..\shared-hosting\sync.php' "$s\htdocs\sync.php"
    Copy-Item '..\shared-hosting\apache.htaccess.example' "$s\htdocs\.htaccess"
    New-Item -ItemType Directory -Path "$s\private" | Out-Null
    Copy-Item $Binary "$s\private\openboard.exe"
    Set-Content -LiteralPath "$s\private\setup-secret" -Value $secret -NoNewline
    Copy-Item '..\shared-hosting\host-check.php' $s
    Copy-Item 'apache-vm\*' $s
    Compress-Archive -Path (Join-Path $s '*') -DestinationPath $serverZip -CompressionLevel Fastest
    # Browser files, as the other two-VM check does it.
    $b = Join-Path $stage 'browser'
    New-Item -ItemType Directory -Path $b | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $b 'node_modules') | Out-Null
    Copy-Item -LiteralPath (Get-Command node.exe).Source -Destination (Join-Path $b 'node.exe')
    foreach ($module in @('playwright', 'playwright-core')) { Copy-Item -LiteralPath "node_modules\$module" -Destination (Join-Path $b 'node_modules') -Recurse }
    Copy-Item 'apache-vm\apache-browser*' $b
    Copy-Item 'apache-vm\ui-run.ps1' $b
    Copy-Item 'ui-check.mjs' $b
    Compress-Archive -Path (Join-Path $b '*') -DestinationPath $browserZip -CompressionLevel Fastest

    Send-Zip $serverVm $serverZip $serverRoot
    Send-Zip $browserVm $browserZip $browserDir
    Invoke-Command -Session $serverVm -ArgumentList $serverRoot, $browserIp, $firewall -ScriptBlock {
        param($d, $ip, $rule)
        New-NetFirewallRule -DisplayName $rule -Direction Inbound -Action Allow -Protocol TCP -LocalPort 8443 -RemoteAddress $ip -Program "$d\apache\bin\httpd.exe" | Out-Null
    }
    Start-GuestTask $serverVm $serverTask "$serverRoot\apache-server.ps1" "-Root $serverRoot -ServerIp $serverIp" $serverRoot
    Wait-GuestFile $serverVm "$serverRoot\server-ready.txt" 120 "$serverRoot\server-error.txt"
    $hostCheck = Invoke-Command -Session $serverVm -ArgumentList $serverRoot -ScriptBlock { param($d) Get-Content "$d\server-hostcheck.txt" -Raw }
    Write-Host "host-check.php on the server VM:`n$($hostCheck.Trim())"

    if ($UiCheck) {
        Start-GuestTask $browserVm $browserTask "$browserDir\ui-run.ps1" "-TestDir $browserDir -ServerIp $serverIp" $browserDir
        Wait-GuestFile $browserVm "$browserDir\ui-exit.txt" 1500
        $ui = Invoke-Command -Session $browserVm -ArgumentList $browserDir -ScriptBlock { param($d) @{ exit = [int](Get-Content "$d\ui-exit.txt"); result = (Get-Content "$d\ui.log" -Raw) } }
        if ($ui.exit -ne 0) { throw "ui-check failed: $($ui.result)" }
        Write-Host $ui.result.Trim()
    } else {
    Invoke-Command -Session $browserVm -ArgumentList $browserDir, $secret -ScriptBlock { param($d, $s) Set-Content -LiteralPath "$d\secret.txt" -Value $s }
    Start-GuestTask $browserVm $browserTask "$browserDir\apache-browser-run.ps1" "-TestDir $browserDir -ServerIp $serverIp" $browserDir
    Wait-GuestFile $browserVm "$browserDir\browser-ready.txt" 180 "$browserDir\browser-exit.txt"
    $seed = Invoke-Command -Session $browserVm -ArgumentList $browserDir -ScriptBlock { param($d) (Get-Content -LiteralPath "$d\seed.txt" -Raw).Trim() }
    Invoke-Command -Session $serverVm -ArgumentList $serverRoot, (New-Code $seed) -ScriptBlock { param($d, $code) Set-Content -LiteralPath "$d\code.txt" -Value $code }
    Start-GuestTask $serverVm $desktopTask "$serverRoot\apache-desktop.ps1" "-Root $serverRoot" $serverRoot
    Wait-GuestFile $serverVm "$serverRoot\desktop-exit.txt" 240
    $desktop = Invoke-Command -Session $serverVm -ArgumentList $serverRoot -ScriptBlock { param($d) @{ exit = [int](Get-Content "$d\desktop-exit.txt"); result = (Get-Content "$d\desktop-result.txt" -Raw); sent = [long](Get-Content "$d\desktop-sent.txt" -ErrorAction SilentlyContinue); received = [long](Get-Content "$d\desktop-received.txt" -ErrorAction SilentlyContinue) } }
    if ($desktop.exit -ne 0) { throw "Desktop client failed: $($desktop.result)" }
    Invoke-Command -Session $browserVm -ArgumentList $browserDir -ScriptBlock { param($d) Set-Content -LiteralPath "$d\desktop-checked.txt" -Value 'done' }
    Wait-GuestFile $browserVm "$browserDir\browser-exit.txt" 60
    $browser = Invoke-Command -Session $browserVm -ArgumentList $browserDir -ScriptBlock { param($d) @{ exit = [int](Get-Content "$d\browser-exit.txt"); result = (Get-Content "$d\browser.log" -Raw); headers = (Get-Content "$d\browser-headers.txt" -Raw -ErrorAction SilentlyContinue) } }
    if ($browser.exit -ne 0) { throw "Browser failed: $($browser.result)" }
    $headers = $browser.headers | ConvertFrom-Json
    foreach ($h in 'content-security-policy', 'x-frame-options', 'strict-transport-security') { if (-not $headers.$h) { throw "Apache did not send $h (check mod_headers and the .htaccess)." } }
    Write-Host $desktop.result.Trim()
    Write-Host $browser.result.Trim()
    Write-Host 'Security headers (CSP, X-Frame-Options, HSTS) came from the real Apache.'
    }
} catch {
    $message = $_.Exception.Message
    foreach ($entry in @(@($serverVm, "$serverRoot\desktop-result.txt"), @($serverVm, "$serverRoot\logs\error.log"), @($serverVm, "$serverRoot\logs\php-error.log"), @($browserVm, "$browserDir\browser.log"))) {
        if (-not $entry[0]) { continue }
        $log = Invoke-Command -Session $entry[0] -ArgumentList $entry[1] -ScriptBlock { param($p) if (Test-Path -LiteralPath $p) { (Get-Content -LiteralPath $p -Tail 25) -join "`n" } } -ErrorAction SilentlyContinue
        if ($log) { Write-Host "--- $($entry[1])`n$log" }
    }
    throw $message
} finally {
    if ($serverVm) {
        Invoke-Command -Session $serverVm -ArgumentList $serverRoot -ScriptBlock { param($d) if (Test-Path -LiteralPath $d) { Set-Content -LiteralPath "$d\stop.txt" -Value 'stop' } } -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 3
    }
    foreach ($pair in @(@($serverVm, $serverRoot, @($serverTask, $desktopTask)), @($browserVm, $browserDir, @($browserTask)))) {
        if (-not $pair[0]) { continue }
        Invoke-Command -Session $pair[0] -ArgumentList $pair[1], $pair[2], $firewall -ScriptBlock {
            param($d, $names, $rule)
            foreach ($name in $names) { Stop-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue; Unregister-ScheduledTask -TaskName $name -Confirm:$false -ErrorAction SilentlyContinue }
            Get-NetFirewallRule -DisplayName $rule -ErrorAction SilentlyContinue | Remove-NetFirewallRule
            Get-CimInstance Win32_Process | Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith("$d\", [StringComparison]::OrdinalIgnoreCase) } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
            Add-Type -Namespace ObWebTest -Name Cred -MemberDefinition '[DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern bool CredDeleteW(string target, int type, int flags);' -ErrorAction SilentlyContinue
            foreach ($line in @(cmdkey /list)) { if ($line -match 'Target:\s*LegacyGeneric:target=(.+OpenBoard sync)\s*$' -and $Matches[1].Contains($d)) { [void][ObWebTest.Cred]::CredDeleteW($Matches[1], 1, 0) } }
            if ($d -match '^C:\\ob-(apache|webtest)-[0-9a-f]{32}$' -and (Test-Path -LiteralPath $d)) { Remove-Item -LiteralPath $d -Recurse -Force -ErrorAction SilentlyContinue }
        } -ErrorAction SilentlyContinue
    }
    @($serverVm, $browserVm) | Where-Object { $_ } | Remove-PSSession
    foreach ($f in $serverZip, $browserZip) { if (Test-Path -LiteralPath $f) { Remove-Item -LiteralPath $f -Force } }
    if ((Split-Path $stage -Leaf) -eq "ob-apache-stage-$taskId" -and (Test-Path -LiteralPath $stage)) { Remove-Item -LiteralPath $stage -Recurse -Force }
}
