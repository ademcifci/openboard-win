# Deploy the web app and sync binary to a shared Linux host (cPanel) over SSH. Run from Windows PowerShell.
#   .\deploy-cpanel.ps1 -SshTarget me@host.example -PublicDir /home/me/public_html/openboard `
#       -PrivateDir /home/me/openboard-private -SiteUrl https://host.example/openboard
# -PublicDir and -PrivateDir are absolute paths on the host; the private folder must be outside the web root.
# Re-running updates the app and binary only: data\ and setup-secret in the private folder are never touched.
# -StageOnly builds everything into a local folder and stops, for a host without SSH (upload with File Manager or FTP).
param(
    [string]$SshTarget, [string]$PublicDir, [string]$PrivateDir, [string]$SiteUrl,
    [int]$SshPort = 22, [switch]$SkipBuild, [switch]$StageOnly, [switch]$ShowRemoteScript
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
if (-not $StageOnly) {
    if (-not ($SshTarget -and $PublicDir -and $PrivateDir -and $SiteUrl)) { throw 'Give -SshTarget, -PublicDir, -PrivateDir and -SiteUrl (or -StageOnly).' }
    if ($SiteUrl -notmatch '^https://') { throw 'SiteUrl must be https://: the sync server refuses plain HTTP.' }
    if (($PublicDir + $PrivateDir) -match "[`"'\s\\]" -or $PublicDir -notmatch '^/' -or $PrivateDir -notmatch '^/') { throw 'PublicDir and PrivateDir must be absolute Unix paths without spaces or quotes.' }
    if ($PrivateDir.TrimEnd('/') -eq $PublicDir.TrimEnd('/') -or $PrivateDir.StartsWith($PublicDir.TrimEnd('/') + '/')) { throw 'PrivateDir must be outside PublicDir.' }
}
function Run([string]$dir, [string]$exe, [string[]]$a) {
    Push-Location $dir
    $ErrorActionPreference = 'Continue'
    try { & $exe @a; if ($LASTEXITCODE -ne 0) { throw "$exe $a failed with exit code $LASTEXITCODE" } } finally { Pop-Location }
}
if (-not $SkipBuild) {
    $env:PATH = 'C:\Program Files\LLVM\bin;' + $env:PATH
    Run (Join-Path $repo 'web\app') 'npm.cmd' @('run', 'wasm')
    Run (Join-Path $repo 'web\app') 'npm.cmd' @('run', 'build')
}
$binary = Join-Path $repo 'web\dist-linux\openboard'
if (-not $SkipBuild -or -not (Test-Path $binary)) { & (Join-Path $PSScriptRoot 'build-linux.ps1') }
$dist = Join-Path $repo 'web\app\dist'
foreach ($p in $dist, $binary) { if (-not (Test-Path $p)) { throw "Missing $p" } }

# Stage: public\ is the web root's content, private\ goes outside it.
$stage = Join-Path ([IO.Path]::GetTempPath()) 'openboard-cpanel-stage'
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory "$stage\public", "$stage\private" | Out-Null
Copy-Item "$dist\*" "$stage\public" -Recurse
Copy-Item "$PSScriptRoot\sync.php" "$stage\public\sync.php"
Copy-Item $binary "$stage\private\openboard"
Copy-Item "$PSScriptRoot\host-check.php" "$stage\private\host-check.php"
$priv = if ($PrivateDir) { $PrivateDir.TrimEnd('/') } else { '/path/to/openboard-private' }
$htaccess = (Get-Content "$PSScriptRoot\apache.htaccess.example" -Raw).TrimEnd() + "`n" +
    "SetEnv OPENBOARD_BINARY `"$priv/openboard`"`nSetEnv OPENBOARD_STORE `"$priv/data/openboard.sqlite`"`n"
[IO.File]::WriteAllText("$stage\public\.htaccess", ($htaccess -replace "`r`n", "`n"), (New-Object Text.UTF8Encoding $false))
if ($StageOnly) {
    "Staged in $stage`: upload public\ (including .htaccess) to the web root and private\ OUTSIDE it, then on the host: mkdir -m 700 data; chmod 700 openboard; put a 20+ character secret in setup-secret (mode 600)."
    return
}

$ssh = @('-p', $SshPort, $SshTarget)
$quoted = { param($s) "'" + ($s -replace "'", "'\''") + "'" }
$remote = @"
set -eu
PUB=$(& $quoted $PublicDir.TrimEnd('/')); PRIV=$(& $quoted $priv); S="`$PRIV/.stage"
umask 077
mkdir -p "`$PRIV/data"; chmod 700 "`$PRIV" "`$PRIV/data"
if [ ! -s "`$PRIV/setup-secret" ]; then head -c 96 /dev/urandom | base64 | tr -dc 'A-Za-z0-9' | head -c 32 > "`$PRIV/setup-secret"; fi
chmod 600 "`$PRIV/setup-secret"
cp "`$S/private/openboard" "`$PRIV/openboard.new"; chmod 700 "`$PRIV/openboard.new"; mv -f "`$PRIV/openboard.new" "`$PRIV/openboard"
cp "`$S/private/host-check.php" "`$PRIV/host-check.php"
umask 022
mkdir -p "`$PUB"
rm -rf "`$PUB/assets"; cp -R "`$S/public/." "`$PUB/"; chmod 644 "`$PUB/.htaccess"
rm -rf "`$S"
echo '--- host check (command-line PHP; the web PHP can differ)'
php "`$PRIV/host-check.php" "`$PRIV/openboard" "`$PRIV/data" "`$PUB" || echo 'HOST CHECK FAILED: read the lines above before using the server.'
echo "SETUP_SECRET=`$(cat "`$PRIV/setup-secret")"
"@ -replace "`r`n", "`n"

if ($ShowRemoteScript) { $remote; return } # for reading, or testing the host side in a container
"Uploading to $SshTarget ..."
$tarCmd = "tar -C `"$stage`" -cf - . | ssh -p $SshPort $SshTarget `"mkdir -p '$priv/.stage' && tar -xf - -C '$priv/.stage'`""
cmd /c $tarCmd
if ($LASTEXITCODE -ne 0) { throw 'Upload failed.' }
$out = $remote | & ssh @ssh 'sh -s'
if ($LASTEXITCODE -ne 0) { $out; throw 'Remote setup failed.' }
$secret = ($out | Where-Object { $_ -like 'SETUP_SECRET=*' }) -replace '^SETUP_SECRET=', ''
$out | Where-Object { $_ -notlike 'SETUP_SECRET=*' }

# What the visitor sees: the app, a protected .htaccess, and a sync server that is configured (401 without a sign-in).
$base = $SiteUrl.TrimEnd('/')
function Code($u) { try { (Invoke-WebRequest $u -UseBasicParsing -MaximumRedirection 0).StatusCode } catch { if ($_.Exception.Response) { [int]$_.Exception.Response.StatusCode } else { $_.Exception.Message } } }
$app = Code "$base/"; $ht = Code "$base/.htaccess"; $api = Code "$base/v1/devices"
"App page:          $app (want 200)"
".htaccess served:  $ht (want 403 or 404)"
"Sync API:          $api (want 401; 503 = environment not reaching PHP, 404 = rewrite rules not applied)"
""
"Next: in the app at $base/ open Settings > Sync, sign in with the setup secret to claim the server, then add the TOTP:"
"Setup secret: $secret"
