$ErrorActionPreference = 'Stop'
$id = [guid]::NewGuid().ToString('N')
$root = Join-Path $env:TEMP "openboard-package-check-$id"
$binary = Join-Path $PSScriptRoot '..\core\target\debug\openboard.exe'
New-Item -ItemType Directory -Path $root | Out-Null
try {
    foreach ($target in @('native', 'shared')) {
        & (Join-Path $PSScriptRoot 'package.ps1') -Target $target -Binary $binary -OutputDirectory $root -Version '0.0.0-test'
        $zip = Join-Path $root "openboard-web-0.0.0-test-$target.zip"
        $unpacked = Join-Path $root $target
        Expand-Archive -LiteralPath $zip -DestinationPath $unpacked
        foreach ($required in @('INSTALL.txt', 'public\index.html', 'public\sw.js', 'public\assets', 'private\openboard.exe')) {
            if (-not (Test-Path -LiteralPath (Join-Path $unpacked $required))) { throw "Package is missing $required." }
        }
        if ($target -eq 'shared') {
            foreach ($required in @('public\sync.php', 'private\host-check.php', 'private\apache.htaccess.example', 'private\README.md')) {
                if (-not (Test-Path -LiteralPath (Join-Path $unpacked $required))) { throw "Shared package is missing $required." }
            }
        } elseif (Test-Path -LiteralPath (Join-Path $unpacked 'public\sync.php')) { throw 'The native package unexpectedly contains the PHP adapter.' }
        if (Get-ChildItem -LiteralPath $unpacked -Recurse -File | Where-Object { $_.Extension -in @('.sqlite', '.db') -or $_.Name -eq '.env' }) { throw 'The package unexpectedly contains private data.' }
        $originalHash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
        $refused = $false
        try { & (Join-Path $PSScriptRoot 'package.ps1') -Target $target -Binary $binary -OutputDirectory $root -Version '0.0.0-test' } catch { $refused = $true }
        if (-not $refused -or (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne $originalHash) { throw 'Packaging did not preserve an existing archive.' }
        $env:OPENBOARD_TEST_EXECUTABLE = Join-Path $unpacked 'private\openboard.exe'
        $env:OPENBOARD_TEST_WEB_ROOT = Join-Path $unpacked 'public'
        if ($target -eq 'shared') {
            # Development router is copied only into this temporary extraction, never into the package.
            Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'shared-hosting\dev-router.php') -Destination (Join-Path $unpacked 'public')
            $env:OPENBOARD_TEST_ROUTER = Join-Path $unpacked 'public\dev-router.php'
            $env:OPENBOARD_TEST_HOST = 'php'
        } else {
            Remove-Item Env:OPENBOARD_TEST_ROUTER, Env:OPENBOARD_TEST_HOST -ErrorAction SilentlyContinue
        }
        Push-Location (Join-Path $PSScriptRoot 'app')
        try { & node.exe sync-check.mjs; if ($LASTEXITCODE -ne 0) { throw "$target package browser check failed." } }
        finally { Pop-Location }
    }
    Write-Host 'PASS native and shared packages: contents, no-overwrite and isolated browser sync.'
} finally {
    if ((Split-Path $root -Parent) -eq $env:TEMP -and (Split-Path $root -Leaf) -eq "openboard-package-check-$id" -and (Test-Path -LiteralPath $root)) {
        $resolved = (Resolve-Path -LiteralPath $root).Path
        if ($resolved -eq $root) { Remove-Item -LiteralPath $resolved -Recurse -Force }
    }
}
