param([string]$TestDir, [string]$DesktopIp)
Set-Location -LiteralPath $TestDir
$env:TEST_DESKTOP_IP = $DesktopIp
& (Join-Path $TestDir 'node.exe') (Join-Path $TestDir 'two-vm-browser.mjs') *> (Join-Path $TestDir 'browser.log')
$LASTEXITCODE | Set-Content -LiteralPath (Join-Path $TestDir 'browser-exit.txt')
