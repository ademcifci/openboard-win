# Prepare the two folders to copy to a shared host. No SSH, no building: it uses web\app\dist and web\dist-linux\openboard.
#   .\prepare-host-files.ps1 -PrivateDir /home/me/openboard-private
# -PrivateDir is the absolute path on the host where you will put the private folder (outside the web root).
# Output: web\host-upload\public (the site) and web\host-upload\private (binary and setup secret). Keeps an existing setup-secret.
param([Parameter(Mandatory)][string]$PrivateDir)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$priv = $PrivateDir.TrimEnd('/')
if ($priv -notmatch '^/[^\s"''\\]+$') { throw 'PrivateDir must be an absolute Unix path without spaces or quotes, e.g. /home/me/openboard-private' }
$dist = Join-Path $repo 'web\app\dist'
$binary = Join-Path $repo 'web\dist-linux\openboard'
if (-not (Test-Path "$dist\index.html")) { throw "Missing $dist (run: cd web\app; npm run wasm; npm run build)" }
if (-not (Test-Path $binary)) { throw "Missing $binary (the Linux binary: web\shared-hosting\build-linux.ps1, or build it on any Linux machine)" }

$out = Join-Path $repo 'web\host-upload'
$secretFile = Join-Path $out 'private\setup-secret'
$secret = if (Test-Path $secretFile) { (Get-Content $secretFile -Raw).Trim() } else { $chars = 'abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789'; -join (1..32 | ForEach-Object { $chars[(Get-Random -Maximum $chars.Length)] }) }
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory "$out\public", "$out\private" | Out-Null
Copy-Item "$dist\*" "$out\public" -Recurse
Copy-Item "$PSScriptRoot\sync.php" "$out\public\sync.php"
Copy-Item $binary "$out\private\openboard"
[IO.File]::WriteAllText("$out\private\setup-secret", $secret, (New-Object Text.UTF8Encoding $false))
$htaccess = (Get-Content "$PSScriptRoot\apache.htaccess.example" -Raw).TrimEnd() + "`n" +
    "SetEnv OPENBOARD_BINARY `"$priv/openboard`"`nSetEnv OPENBOARD_STORE `"$priv/data/openboard.sqlite`"`n"
[IO.File]::WriteAllText("$out\public\.htaccess", ($htaccess -replace "`r`n", "`n"), (New-Object Text.UTF8Encoding $false))

@"

Ready in $out

1. Copy the CONTENTS of  $out\public
   to your site folder, e.g. /home/me/public_html/openboard   (it includes the hidden .htaccess; turn on "Show hidden files" in File Manager)
2. Copy the FOLDER  $out\private
   to $priv   (outside public_html)
3. On the host, in $priv, create a folder named data, then set permissions:
     $priv            700
     $priv/data       700
     $priv/openboard  700
     $priv/setup-secret  600
   (cPanel File Manager: right-click > Change Permissions. Or in the Terminal: chmod 700 data openboard; chmod 600 setup-secret)
4. Open your site, go to Settings > Sync, and claim the server with this setup secret:
     $secret

Environment variables are set in the site's .htaccess (OPENBOARD_BINARY and OPENBOARD_STORE). The secret is read from private/setup-secret.
Do not copy host-upload as a whole into the web root: private\ must stay outside it.
"@
