# Deploy the built web app to a local web root and the sync binary to a private folder. Never deletes in PrivateDir.
param(
    [Parameter(Mandatory)][string]$PublicDir,
    [Parameter(Mandatory)][string]$PrivateDir,
    [switch]$SkipBuild
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path

function Full([string]$p) { [IO.Path]::GetFullPath($p).TrimEnd('\') + '\' }
$pub = Full $PublicDir
$priv = Full $PrivateDir
if ($pub -eq [IO.Path]::GetPathRoot($pub)) { throw "PublicDir must not be a drive root: $pub" }
if ($pub.StartsWith($priv, 'OrdinalIgnoreCase') -or $priv.StartsWith($pub, 'OrdinalIgnoreCase')) {
    throw "PublicDir and PrivateDir must be different and neither may be inside the other: $pub / $priv"
}

function Run([string]$dir, [string]$exe, [string[]]$a) {
    Push-Location $dir
    $ErrorActionPreference = 'Continue' # PS 5.1 turns native stderr (cargo warnings) into errors under Stop; exit code decides
    try { & $exe @a; if ($LASTEXITCODE -ne 0) { throw "$exe $a failed with exit code $LASTEXITCODE" } } finally { Pop-Location }
}

if (-not $SkipBuild) {
    $env:PATH = 'C:\Program Files\LLVM\bin;' + $env:PATH
    Run (Join-Path $repo 'web\app') 'npm.cmd' @('run', 'wasm')
    Run (Join-Path $repo 'web\app') 'npm.cmd' @('run', 'build')
    Run (Join-Path $repo 'full') 'cargo' @('build', '--release', '--features', 'sync-http')
}

$dist = Join-Path $repo 'web\app\dist'
$exe = Join-Path $repo 'full\target\release\openboard.exe'
foreach ($p in $dist, $exe) { if (-not (Test-Path $p)) { throw "Missing $p (run without -SkipBuild)" } }

# /MIR only touches PublicDir; sync.php and .htaccess are copied after it so they always survive.
robocopy $dist $pub /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "robocopy failed with exit code $LASTEXITCODE" }
Copy-Item (Join-Path $PSScriptRoot 'sync.php') (Join-Path $pub 'sync.php') -Force
Copy-Item (Join-Path $PSScriptRoot 'apache.htaccess.example') (Join-Path $pub '.htaccess') -Force
New-Item -ItemType Directory -Force $priv | Out-Null
Copy-Item $exe (Join-Path $priv 'openboard.exe') -Force

Write-Host "Mirrored $dist -> $pub"
Write-Host "Copied sync.php and .htaccess -> $pub"
Write-Host "Copied openboard.exe -> $priv (data and secret untouched)"
exit 0 # robocopy leaves 1-7 in LASTEXITCODE on success
