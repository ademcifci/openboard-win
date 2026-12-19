# Runs on the server VM as the signed-in user: fills in the config, makes a throwaway certificate, runs host-check.php,
# starts Apache and waits for stop.txt. Results go to server-*.txt in $Root.
param([string]$Root, [string]$ServerIp)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $Root
$slash = $Root.Replace('\', '/')
$apache = $null
try {
    foreach ($d in 'logs', 'tls', 'private\data', 'private\tmp') { New-Item -ItemType Directory -Force -Path (Join-Path $Root $d) | Out-Null }
    foreach ($pair in @(@('httpd.conf.in', 'apache\conf\httpd.conf'), @('php.ini.in', 'php\php.ini'))) {
        (Get-Content -LiteralPath (Join-Path $Root $pair[0]) -Raw).Replace('__ROOT__', $slash).Replace('__SERVER_IP__', $ServerIp) |
            Set-Content -LiteralPath (Join-Path $Root $pair[1]) -Encoding ascii
    }
    $env:OPENSSL_CONF = Join-Path $Root 'apache\conf\openssl.cnf'
    $ErrorActionPreference = 'Continue' # openssl reports progress on stderr
    & (Join-Path $Root 'apache\bin\openssl.exe') req -x509 -newkey rsa:2048 -nodes -days 2 -subj '/CN=openboard-test' -addext "subjectAltName=IP:$ServerIp" `
        -keyout (Join-Path $Root 'tls\server.key') -out (Join-Path $Root 'tls\server.crt') 2>&1 | Out-Null
    $ErrorActionPreference = 'Stop'
    if ($LASTEXITCODE -ne 0) { throw 'openssl could not make the certificate.' }
    $ErrorActionPreference = 'Continue' # php and httpd report on stderr
    $php = Join-Path $Root 'php\php.exe'
    $check = & $php (Join-Path $Root 'host-check.php') (Join-Path $Root 'private\openboard.exe') (Join-Path $Root 'private') (Join-Path $Root 'htdocs') 2>&1 | Out-String
    $check | Set-Content -LiteralPath 'server-hostcheck.txt'
    $test = & (Join-Path $Root 'apache\bin\httpd.exe') -t -f (Join-Path $Root 'apache\conf\httpd.conf') 2>&1 | Out-String
    $ErrorActionPreference = 'Stop'
    if ($test -notmatch 'Syntax OK') { throw "Apache config: $test" }
    $env:PATH = (Join-Path $Root 'php') + ';' + $env:PATH # php_sqlite3.dll finds libsqlite3.dll here
    $apache = Start-Process -FilePath (Join-Path $Root 'apache\bin\httpd.exe') -ArgumentList @('-f', (Join-Path $Root 'apache\conf\httpd.conf')) -WorkingDirectory $Root -WindowStyle Hidden -PassThru
    $deadline = (Get-Date).AddSeconds(30)
    do { Start-Sleep -Milliseconds 300; $up = [bool](Get-NetTCPConnection -State Listen -LocalPort 8443 -ErrorAction SilentlyContinue) } while (-not $up -and -not $apache.HasExited -and (Get-Date) -lt $deadline)
    if (-not $up) { throw "Apache did not start. $(Get-Content (Join-Path $Root 'logs\error.log') -Raw -ErrorAction SilentlyContinue)" }
    'ready' | Set-Content -LiteralPath 'server-ready.txt'
    while (-not (Test-Path -LiteralPath 'stop.txt')) { Start-Sleep -Milliseconds 500 }
} catch {
    $_.Exception.Message | Set-Content -LiteralPath 'server-error.txt'
} finally {
    if ($apache -and -not $apache.HasExited) { Stop-Process -Id $apache.Id -Force -ErrorAction SilentlyContinue }
    Get-CimInstance Win32_Process | Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith("$Root\", [StringComparison]::OrdinalIgnoreCase) } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
}
