param([string]$TestDir, [string]$BrowserIp)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $TestDir
$store = Join-Path $TestDir 'desktop.sqlite'
$exe = Join-Path $TestDir 'openboard.exe'
$proxy = $null
$service = $null
function Invoke-Board([string[]]$arguments) {
    $previous = $ErrorActionPreference
    try { $ErrorActionPreference = 'Continue'; $output = & $exe --store $store @arguments 2>&1 }
    finally { $ErrorActionPreference = $previous }
    if ($LASTEXITCODE -ne 0) { throw ($output | Out-String) }
    return ($output | Out-String)
}
try {
    $proxy = Start-Process -FilePath (Join-Path $TestDir 'node.exe') -ArgumentList @('two-vm-proxy.mjs', $BrowserIp) -WorkingDirectory $TestDir -WindowStyle Hidden -PassThru -RedirectStandardError (Join-Path $TestDir 'proxy.err')
    Start-Sleep -Seconds 1
    [void](Invoke-Board -arguments @('sync', 'enable', '--name', 'Temporary desktop VM'))
    $code = (Get-Content -LiteralPath (Join-Path $TestDir 'code.txt') -Raw).Trim()
    [void](Invoke-Board -arguments @('sync', 'server', 'login', 'http://127.0.0.1:18792', $code))
    $deadline = (Get-Date).AddSeconds(60)
    do {
        [void](Invoke-Board -arguments @('sync', 'run', '--once'))
        $hasProject = (Invoke-Board -arguments @('projects')) -match 'VM sync'
        if (-not $hasProject) { Start-Sleep -Milliseconds 500 }
    } while (-not $hasProject -and (Get-Date) -lt $deadline)
    if (-not $hasProject) { throw 'The browser project did not reach the desktop.' }
    $service = Start-Process -FilePath $exe -ArgumentList @('--store', $store, 'sync', 'serve') -WorkingDirectory $TestDir -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $TestDir 'service.log') -RedirectStandardError (Join-Path $TestDir 'service.err')
    $deadline = (Get-Date).AddSeconds(30)
    do { Start-Sleep -Milliseconds 250; $ready = (Test-Path 'service.log') -and ((Get-Content 'service.log' -Raw) -match 'Serving as'); if ($service.HasExited) { throw 'Desktop sync service exited.' } } while (-not $ready -and (Get-Date) -lt $deadline)
    if (-not $ready) { throw 'Desktop sync service did not start.' }
    [void](Invoke-Board -arguments @('add', 'VM sync', 'From desktop VM'))
    [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds() | Set-Content -LiteralPath 'desktop-sent.txt'
    $deadline = (Get-Date).AddSeconds(120)
    do {
        Start-Sleep -Milliseconds 500
        $found = (Invoke-Board -arguments @('search', 'From browser VM')) -match 'From browser VM'
    } while (-not $found -and (Get-Date) -lt $deadline)
    if (-not $found) { throw 'The browser task did not reach the desktop.' }
    [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds() | Set-Content -LiteralPath 'desktop-received.txt'
    'PASS desktop received browser task and sent a desktop task' | Set-Content -LiteralPath 'desktop-result.txt'
    0 | Set-Content -LiteralPath 'desktop-exit.txt'
} catch {
    $_.Exception.Message | Set-Content -LiteralPath 'desktop-result.txt'
    1 | Set-Content -LiteralPath 'desktop-exit.txt'
} finally {
    if ($service -and -not $service.HasExited) { Stop-Process -Id $service.Id -Force -ErrorAction SilentlyContinue }
    if ($proxy -and -not $proxy.HasExited) { Stop-Process -Id $proxy.Id -Force -ErrorAction SilentlyContinue }
}
