# Exercises `openboard mcp` on a temp store: initialize, then list_projects.
param([switch]$Debug)

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "test-app.ps1")
Stop-StaleTestApp

$windows = Split-Path $PSScriptRoot -Parent
$configuration = if ($Debug) { "Debug" } else { "Release" }
$out = Join-Path $windows "OpenBoard.Win\bin\x64\$configuration\net10.0-windows10.0.26100.0\win-x64"
$cli = Join-Path $out "openboard.exe"
if (-not (Test-Path $cli)) { throw "Build first (.\build.ps1): $cli" }

$root = Join-Path ([IO.Path]::GetTempPath()) ("openboard-mcp-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $root | Out-Null
$store = Join-Path $root "OpenBoard\OpenBoard.sqlite"
& dotnet run --project (Join-Path $PSScriptRoot "DumpProjects\DumpProjects.csproj") -- --seed $store | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Could not seed the isolated store." }

$lines = @(
    '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}'
    '{"jsonrpc":"2.0","method":"notifications/initialized"}'
    '{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"list_projects","arguments":{}}}'
    '{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"create_task","arguments":{"project":"ST","title":"Blocker"}}}'
    '{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"create_task","arguments":{"project":"ST","title":"Blocked"}}}'
    '{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"link_tasks","arguments":{"id":"ST-1","kind":"blocks","target":"ST-2"}}}'
    '{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"link_tasks","arguments":{"id":"ST-2","kind":"blocks","target":"ST-1"}}}'
)

$psi = New-Object System.Diagnostics.ProcessStartInfo
$psi.FileName = $cli
$psi.Arguments = "mcp --store `"$store`""
$psi.RedirectStandardInput = $true
$psi.RedirectStandardOutput = $true
$psi.RedirectStandardError = $true
$psi.UseShellExecute = $false
$psi.CreateNoWindow = $true
# Why: .NET Framework uses [Console]::InputEncoding for child stdin; on CP 65001 that emits a BOM and breaks the first JSON line.
$savedInputEncoding = [Console]::InputEncoding
try {
    [Console]::InputEncoding = New-Object System.Text.UTF8Encoding($false)
    $proc = [System.Diagnostics.Process]::Start($psi)
} finally {
    [Console]::InputEncoding = $savedInputEncoding
}
if (-not $proc) { throw "Could not start openboard mcp." }

try {
    foreach ($line in $lines) {
        $proc.StandardInput.WriteLine($line)
    }
    $proc.StandardInput.Close()

    $stdout = $proc.StandardOutput.ReadToEnd()
    $stderr = $proc.StandardError.ReadToEnd()
    if (-not $proc.WaitForExit(15000)) {
        $proc.Kill()
        throw "openboard mcp did not exit within 15 seconds."
    }
    if ($proc.ExitCode -ne 0) {
        throw "openboard mcp exited $($proc.ExitCode). stderr: $stderr"
    }

    $responses = $stdout.Trim() -split "`n" | Where-Object { $_.Trim() }
    if ($responses.Count -lt 6) {
        throw "Expected six JSON-RPC responses; got: $stdout"
    }

    $init = $responses[0] | ConvertFrom-Json
    if ($init.error) { throw "initialize failed: $($init.error.message)" }
    if ($init.result.serverInfo.name -ne "openboard") {
        throw "initialize serverInfo.name was '$($init.result.serverInfo.name)'."
    }

    $list = $responses[1] | ConvertFrom-Json
    if ($list.error) { throw "list_projects failed: $($list.error.message)" }
    $text = $list.result.content[0].text
    if ($text -notmatch "Smoke test") {
        throw "list_projects did not mention the seeded project. text: $text"
    }

    # link_tasks: the first call links, the reverse is a loop and must be refused as a tool error.
    $linked = $responses[4] | ConvertFrom-Json
    if ($linked.error -or $linked.result.isError -or $linked.result.content[0].text -notmatch "ST-2") {
        throw "link_tasks did not link ST-1 to ST-2: $($responses[4])"
    }
    $loop = $responses[5] | ConvertFrom-Json
    if (-not ($loop.error -or $loop.result.isError)) {
        throw "link_tasks accepted a blocks loop: $($responses[5])"
    }

    Write-Host "MCP smoke passed ($($responses.Count) responses)."
}
finally {
    if (-not $proc.HasExited) { $proc.Kill() }
    Remove-Item -Recurse -Force $root -ErrorAction SilentlyContinue
}