# Runs on the server VM as the signed-in user: a desktop-style CLI client of the Apache server over loopback HTTP.
param([string]$Root)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $Root
$store = Join-Path $Root 'desktop.sqlite'
$exe = Join-Path $Root 'private\openboard.exe'
function Invoke-Board([string[]]$arguments) {
    $previous = $ErrorActionPreference
    try { $ErrorActionPreference = 'Continue'; $output = & $exe --store $store @arguments 2>&1 }
    finally { $ErrorActionPreference = $previous }
    if ($LASTEXITCODE -ne 0) { throw ($output | Out-String) }
    return ($output | Out-String)
}
try {
    [void](Invoke-Board -arguments @('sync', 'enable', '--name', 'Temporary desktop on the Apache VM'))
    $code = (Get-Content -LiteralPath 'code.txt' -Raw).Trim()
    [void](Invoke-Board -arguments @('sync', 'server', 'login', 'http://127.0.0.1:8080', $code))
    $deadline = (Get-Date).AddSeconds(60)
    do {
        [void](Invoke-Board -arguments @('sync', 'run', '--once'))
        $has = (Invoke-Board -arguments @('projects')) -match 'VM sync'
        if (-not $has) { Start-Sleep -Milliseconds 500 }
    } while (-not $has -and (Get-Date) -lt $deadline)
    if (-not $has) { throw 'The browser project did not reach the desktop through Apache.' }
    [void](Invoke-Board -arguments @('add', 'VM sync', 'From desktop VM'))
    [void](Invoke-Board -arguments @('sync', 'run', '--once'))
    [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds() | Set-Content -LiteralPath 'desktop-sent.txt'
    $deadline = (Get-Date).AddSeconds(120)
    do {
        Start-Sleep -Milliseconds 500
        [void](Invoke-Board -arguments @('sync', 'run', '--once'))
        $found = (Invoke-Board -arguments @('search', 'From browser VM')) -match 'From browser VM'
    } while (-not $found -and (Get-Date) -lt $deadline)
    if (-not $found) { throw 'The browser task did not reach the desktop through Apache.' }
    [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds() | Set-Content -LiteralPath 'desktop-received.txt'
    'PASS desktop client received the browser task and sent one, through Apache and PHP' | Set-Content -LiteralPath 'desktop-result.txt'
    0 | Set-Content -LiteralPath 'desktop-exit.txt'
} catch {
    $_.Exception.Message | Set-Content -LiteralPath 'desktop-result.txt'
    1 | Set-Content -LiteralPath 'desktop-exit.txt'
}
