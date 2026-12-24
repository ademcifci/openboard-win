param([string]$TestDir, [string]$ServerIp)
Set-Location -LiteralPath $TestDir
$env:OPENBOARD_TEST_ORIGIN = "https://${ServerIp}:8443/"
$env:OPENBOARD_TEST_BROWSER = 'msedge'
& (Join-Path $TestDir 'node.exe') (Join-Path $TestDir 'ui-check.mjs') *> (Join-Path $TestDir 'ui.log')
$LASTEXITCODE | Set-Content -LiteralPath (Join-Path $TestDir 'ui-exit.txt')
