# Builds Release and packs a portable zip for distribution/winget.
# With -Installer it also builds dist\OpenBoard-Setup.exe (needs Inno Setup 6 or later: https://jrsoftware.org/isinfo.php).
# With -Msi it also builds dist\OpenBoard-Setup.msi, a per-user Windows Installer package (WiX comes from NuGet).
#
# The version comes from the VERSION file next to this script (edit it to bump the release), or -Version.
param(
    [string]$Version = "",
    [switch]$Installer,
    [switch]$Msi
)

$ErrorActionPreference = "Stop"
$here = $PSScriptRoot
if (-not $Version) { $Version = (Get-Content -LiteralPath (Join-Path $here "VERSION") -Raw).Trim() }
Write-Host "Packaging OpenBoard $Version"
$dist = Join-Path $here "dist"
$stage = Join-Path $dist "OpenBoard-$Version-win-x64"

& (Join-Path $here "build.ps1") -Version $Version -ReleaseDate (Get-Date -Format "yyyy-MM-dd")
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$outRoot = Join-Path $here "OpenBoard.Win\bin\x64\Release\net10.0-windows10.0.26100.0\win-x64"
# The exe is normally right in the output folder; fall back to a subfolder in case the layout changes.
$appDir = if (Test-Path (Join-Path $outRoot "OpenBoard.Win.exe")) {
    Get-Item -LiteralPath $outRoot
} else {
    Get-ChildItem -Path $outRoot -Recurse -Directory | Where-Object {
        Test-Path (Join-Path $_.FullName "OpenBoard.Win.exe")
    } | Select-Object -First 1
}
if (-not $appDir) {
    throw "Release build output not found under $outRoot"
}

if (Test-Path $stage) {
    Remove-Item -Recurse -Force $stage
}
New-Item -ItemType Directory -Force -Path $stage | Out-Null
Copy-Item -Path (Join-Path $appDir.FullName "*") -Destination $stage -Recurse -Force

$zip = Join-Path $dist "OpenBoard-$Version-win-x64.zip"
if (Test-Path $zip) { Remove-Item -Force $zip }
Compress-Archive -Path $stage -DestinationPath $zip -CompressionLevel Optimal

Write-Host "Created $zip"

if ($Installer) {
    $iscc = (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source
    if (-not $iscc) {
        $iscc = @(
            "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "${env:ProgramFiles}\Inno Setup 6\ISCC.exe",
            "${env:ProgramFiles}\Inno Setup 7\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 7\ISCC.exe",
            # winget installs it per user when not elevated.
            "${env:LOCALAPPDATA}\Programs\Inno Setup 6\ISCC.exe", "${env:LOCALAPPDATA}\Programs\Inno Setup 7\ISCC.exe"
        ) | Where-Object { Test-Path $_ } | Select-Object -First 1
    }
    if (-not $iscc) {
        throw "Inno Setup was not found. Install it from https://jrsoftware.org/isinfo.php (or `winget install JRSoftware.InnoSetup`) and run again."
    }

    & $iscc "/DAppVersion=$Version" "/DSourceDir=$stage" "/DOutputDir=$dist" (Join-Path $here "installer\OpenBoard.iss")
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $setup = Join-Path $dist "OpenBoard-Setup.exe"
    Write-Host "Created $setup"
    Write-Host "SHA256 $((Get-FileHash $setup -Algorithm SHA256).Hash)"
}

if ($Msi) {
    # An MSI version is numeric (major.minor.build); a suffix such as -local is dropped.
    $msiVersion = if ($Version -match '^\d+\.\d+\.\d+') { $Matches[0] } else { "0.0.0" }
    $msiProject = Join-Path $here "installer\msi"
    # WiX's up-to-date check ignores a changed version, so an old package would be reused: always start clean.
    Remove-Item -LiteralPath (Join-Path $msiProject "bin"), (Join-Path $msiProject "obj") -Recurse -Force -ErrorAction SilentlyContinue
    & dotnet build (Join-Path $msiProject "OpenBoard.Msi.wixproj") -c Release "-p:SourceDir=$stage" "-p:InstallerVersion=$msiVersion"
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $built = Join-Path $msiProject "bin\Release\OpenBoard-Setup.msi"
    if (-not (Test-Path $built)) { throw "The MSI was not produced at $built." }
    # Unlike the installer .exe, the MSI keeps its version in the name, as the zip does.
    $msiPath = Join-Path $dist "OpenBoard-$Version-win-x64.msi"
    Copy-Item -LiteralPath $built -Destination $msiPath -Force
    Write-Host "Created $msiPath (version $msiVersion)"
    Write-Host "SHA256 $((Get-FileHash $msiPath -Algorithm SHA256).Hash)"
}

Write-Host "For winget: see dist/winget/OpenBoard.Wininstaller.yaml (update version, URL and SHA256 of the installer)"