param([string]$TestDir, [string]$ServerIp)
Set-Location -LiteralPath $TestDir
$env:TEST_SERVER_IP = $ServerIp
$env:TEST_SETUP_SECRET = (Get-Content -LiteralPath (Join-Path $TestDir 'secret.txt') -Raw).Trim() # not an argument: spaces and quotes do not survive the task command line
& (Join-Path $TestDir 'node.exe') (Join-Path $TestDir 'apache-browser.mjs') *> (Join-Path $TestDir 'browser.log')
$LASTEXITCODE | Set-Content -LiteralPath (Join-Path $TestDir 'browser-exit.txt')
