param(
    [Parameter(Mandatory)][ValidateSet('native', 'shared')][string]$Target,
    [Parameter(Mandatory)][string]$Binary,
    [string]$OutputDirectory,
    [string]$Version
)
$ErrorActionPreference = 'Stop'
# Defaults are set here, not in param(): Windows PowerShell 5.1 leaves $PSScriptRoot empty while it evaluates a param default.
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $PSScriptRoot 'dist' }
if (-not $Version) { $Version = (Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\windows\VERSION') -Raw).Trim() }
if ($Version -notmatch '^[0-9A-Za-z][0-9A-Za-z.+-]*$') { throw 'Version must contain only letters, numbers, dots, plus or hyphens.' }
$binaryFile = Get-Item -LiteralPath $Binary
if ($binaryFile.PSIsContainer -or $binaryFile.Name -notin @('openboard', 'openboard.exe')) { throw 'Choose an openboard or openboard.exe binary built for the target host.' }
if ($binaryFile.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'The binary must be a regular file.' }
$assets = Join-Path $PSScriptRoot 'app\dist'
foreach ($item in @('index.html', 'sw.js', 'assets')) { if (-not (Test-Path -LiteralPath (Join-Path $assets $item))) { throw 'Build the web assets first (npm run wasm, then npm run build in web/app).' } }
$unexpected = @(Get-ChildItem -LiteralPath $assets -Force | Where-Object { $_.Name -notin @('index.html', 'sw.js', 'assets') })
if ($unexpected.Count) { throw 'The web build directory contains unexpected files. Rebuild it before packaging.' }
if ((Get-Item -LiteralPath $assets).Attributes -band [IO.FileAttributes]::ReparsePoint -or @(Get-ChildItem -LiteralPath $assets -Force -Recurse | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }).Count) { throw 'The web build must not contain links.' }

New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$output = (Resolve-Path -LiteralPath $OutputDirectory).Path
$archive = Join-Path $output "openboard-web-$Version-$Target.zip"
if (Test-Path -LiteralPath $archive) { throw "The package already exists: $archive" }
$id = [guid]::NewGuid().ToString('N')
$stage = Join-Path $env:TEMP "openboard-web-package-$id"
$temporaryArchive = Join-Path $output ".openboard-web-package-$id.tmp.zip"
try {
    New-Item -ItemType Directory -Path (Join-Path $stage 'public'), (Join-Path $stage 'private') | Out-Null
    Copy-Item -LiteralPath (Join-Path $assets 'index.html'), (Join-Path $assets 'sw.js') -Destination (Join-Path $stage 'public')
    Copy-Item -LiteralPath (Join-Path $assets 'assets') -Destination (Join-Path $stage 'public') -Recurse
    Copy-Item -LiteralPath $binaryFile.FullName -Destination (Join-Path $stage 'private')
    if ($Target -eq 'shared') {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'shared-hosting\sync.php') -Destination (Join-Path $stage 'public')
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'shared-hosting\host-check.php'), (Join-Path $PSScriptRoot 'shared-hosting\apache.htaccess.example'), (Join-Path $PSScriptRoot 'shared-hosting\README.md') -Destination (Join-Path $stage 'private')
        $instructions = @'
OpenBoard shared-host package

Upload the contents of public/ to the HTTPS web root. Keep private/, the store, backups and configuration outside
the web root; do not extract the whole archive into public_html. On Unix, set the binary executable (chmod 700).
Follow private/README.md to run the host check, configure the private environment and route /v1/* to sync.php.
This package does not certify compatibility with any host. Test the actual host and restore a backup before use.
'@
    } else {
        $instructions = @'
OpenBoard native server package

Keep private/, the store, backups and configuration outside public/. On Unix, set the binary executable (chmod 700).
Set OPENBOARD_SETUP_SECRET to a private secret of at least 20 characters, then run:
  <private-directory>/openboard --store <private-store-path> serve --web-root <public-directory>
The listener binds to loopback. Use a properly configured HTTPS reverse proxy for other devices. Keep the store and
its sidecars on one host, and test a backup and restore before relying on the server.
'@
    }
    Set-Content -LiteralPath (Join-Path $stage 'INSTALL.txt') -Value $instructions -Encoding UTF8
    Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $temporaryArchive -CompressionLevel Optimal
    [IO.File]::Move($temporaryArchive, $archive)
    Write-Host "Created $archive"
} finally {
    if (Test-Path -LiteralPath $temporaryArchive) { Remove-Item -LiteralPath $temporaryArchive -Force }
    if ((Split-Path $stage -Parent) -eq $env:TEMP -and (Split-Path $stage -Leaf) -eq "openboard-web-package-$id" -and (Test-Path -LiteralPath $stage)) {
        $resolved = (Resolve-Path -LiteralPath $stage).Path
        if ($resolved -eq $stage) { Remove-Item -LiteralPath $resolved -Recurse -Force }
    }
}
