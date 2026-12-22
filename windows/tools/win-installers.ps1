# Installs, upgrades and uninstalls the real installers from dist\ (OpenBoard-Setup.exe and OpenBoard-Setup.msi,
# built by `.\package.ps1 -Version x.y.z -Installer -Msi`) and checks what each one leaves behind.
#
#   powershell -File tools\win-installers.ps1 [-SkipExe] [-SkipMsi]
#
# This really installs OpenBoard for the current user and removes it again, so it refuses to run if OpenBoard is
# already installed. It never touches your projects: the data folder's file list is compared before and after.
param(
    [switch]$SkipExe,
    [switch]$SkipMsi
)

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "test-app.ps1")
. (Join-Path $PSScriptRoot "test-log.ps1")
Stop-StaleTestApp

$windows = Split-Path $PSScriptRoot -Parent
$dist = Join-Path $windows "dist"
$install = Join-Path $env:LOCALAPPDATA "Programs\OpenBoard"
$shortcut = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\OpenBoard.lnk"
$innoKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{284FCBF1-22C7-4E92-ACA5-6D7F43708033}_is1"
$realData = Join-Path $env:LOCALAPPDATA "OpenBoard"
$failures = @()

# A per-user MSI records its uninstall entry under HKLM (the installer service writes it).
function Get-MsiEntries {
    Get-ChildItem "HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall" -ErrorAction SilentlyContinue |
        Get-ItemProperty -ErrorAction SilentlyContinue |
        Where-Object { $_.DisplayName -eq "OpenBoard" -and $_.WindowsInstaller -eq 1 }
}

function Get-DataListing {
    if (-not (Test-Path $realData)) { return "" }
    (Get-ChildItem $realData -Recurse -File | Sort-Object FullName | ForEach-Object { "$($_.FullName)|$($_.Length)" }) -join "`n"
}

function Step([string] $name, [scriptblock] $body) {
    $started = Get-Date
    $watch = [Diagnostics.Stopwatch]::StartNew()
    try { & $body; Complete-Step $name $started $watch $null }
    catch { Complete-Step $name $started $watch $_; $script:failures += $name }
}

function Assert([bool] $condition, [string] $message) { if (-not $condition) { throw $message } }

function Install-Msi([string] $path) {
    (Start-Process msiexec.exe -ArgumentList "/i", "`"$path`"", "/qn", "/norestart" -Wait -PassThru).ExitCode
}

function Test-InstalledAppRuns {
    # Starts the installed copy on an empty data folder, so it never opens your real store.
    $data = Join-Path ([System.IO.Path]::GetTempPath()) ("openboard-installtest-" + [guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory $data | Out-Null
    $saved = @($env:LOCALAPPDATA, $env:OPENBOARD_PREFERENCES_DIR)
    try {
        $env:LOCALAPPDATA = $data; $env:OPENBOARD_PREFERENCES_DIR = $data
        Push-Location $install
        $app = Start-Process (Join-Path $install "OpenBoard.Win.exe") -PassThru
        Pop-Location
        Register-TestApp $app
        Start-Sleep -Seconds 8
        $alive = -not $app.HasExited
        if ($alive) { Stop-Process -Id $app.Id -Force }
        Unregister-TestApp
        Assert $alive "The installed app exited within 8 seconds."
    }
    finally { $env:LOCALAPPDATA = $saved[0]; $env:OPENBOARD_PREFERENCES_DIR = $saved[1] }
}

# Never run over a real installation: this test installs and removes OpenBoard.
if ((Test-Path $install) -or (Test-Path $innoKey) -or @(Get-MsiEntries).Count -gt 0) {
    throw "OpenBoard is already installed for this user ($install). Uninstall it first: this test installs and removes OpenBoard."
}

$stage = Get-ChildItem $dist -Directory -Filter "OpenBoard-*-win-x64" | Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $stage) { throw "Nothing staged in $dist. Run .\package.ps1 -Version x.y.z -Installer -Msi first." }
$stagedFiles = (Get-ChildItem $stage.FullName -Recurse -File | Measure-Object).Count
$dataBefore = Get-DataListing

try {
    if (-not $SkipExe) {
        $setup = Join-Path $dist "OpenBoard-Setup.exe"
        Assert (Test-Path $setup) "dist\OpenBoard-Setup.exe is missing (package.ps1 -Installer)."
        $silent = @("/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/CURRENTUSER")

        Step "EXE: installs for the current user with no administrator prompt" {
            $code = (Start-Process $setup -ArgumentList $silent -Wait -PassThru).ExitCode
            Assert ($code -eq 0) "Setup exited with $code."
            Assert (Test-Path (Join-Path $install "OpenBoard.Win.exe")) "OpenBoard.Win.exe is not in $install."
            Assert (Test-Path (Join-Path $install "openboard.exe")) "The openboard command is not in $install."
            $exeVersion = (Get-Item (Join-Path $install "OpenBoard.Win.exe")).VersionInfo.ProductVersion
            $wantVersion = (Get-Content (Join-Path $PSScriptRoot "..\VERSION") -Raw).Trim()
            Assert ($exeVersion -eq $wantVersion) "The installed exe says version '$exeVersion', expected '$wantVersion'."
            $count = (Get-ChildItem $install -Recurse -File | Measure-Object).Count
            # The installer adds its own uninstaller (unins000.exe and .dat).
            Assert ($count -eq $stagedFiles + 2) "Installed $count files, expected $($stagedFiles + 2)."
        }
        Step "EXE: Start menu shortcut and an Apps entry with the right details" {
            Assert (Test-Path $shortcut) "No Start menu shortcut."
            $entry = Get-ItemProperty $innoKey
            Assert ($entry.DisplayName -like "OpenBoard*") "Apps entry name is '$($entry.DisplayName)'."
            Assert ($entry.Publisher -eq "OpenBoard contributors") "Publisher is '$($entry.Publisher)'."
        }
        Step "EXE: the installed app starts" { Test-InstalledAppRuns }
        Step "EXE: running the installer again upgrades in place" {
            $code = (Start-Process $setup -ArgumentList $silent -Wait -PassThru).ExitCode
            Assert ($code -eq 0) "Second run exited with $code."
            Assert (Test-Path (Join-Path $install "OpenBoard.Win.exe")) "The app is gone after the upgrade."
        }
        Step "EXE: uninstall removes the program, shortcut and Apps entry" {
            $code = (Start-Process (Join-Path $install "unins000.exe") -ArgumentList "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART" -Wait -PassThru).ExitCode
            Start-Sleep -Seconds 2
            Assert ($code -eq 0) "Uninstaller exited with $code."
            Assert (-not (Test-Path (Join-Path $install "OpenBoard.Win.exe"))) "The program is still installed."
            Assert (-not (Test-Path $shortcut)) "The Start menu shortcut is still there."
            Assert (-not (Test-Path $innoKey)) "The Apps entry is still there."
        }
    }

    if (-not $SkipMsi) {
        $msiFile = Get-ChildItem $dist -Filter "OpenBoard-*-win-x64.msi" | Sort-Object LastWriteTime -Descending | Select-Object -First 1
        Assert ($null -ne $msiFile) "No dist\OpenBoard-<version>-win-x64.msi (package.ps1 -Msi)."
        $msi = $msiFile.FullName
        $nameVersion = [regex]::Match($msiFile.Name, '^OpenBoard-(\d+\.\d+\.\d+)-win-x64\.msi$').Groups[1].Value
        $shippedVersion = $null

        Step "MSI: installs for the current user with no administrator prompt" {
            $code = Install-Msi $msi
            Assert ($code -eq 0) "msiexec exited with $code."
            Assert (Test-Path (Join-Path $install "OpenBoard.Win.exe")) "OpenBoard.Win.exe is not in $install."
            Assert (Test-Path (Join-Path $install "openboard.exe")) "The openboard command is not in $install."
            $exeVersion = (Get-Item (Join-Path $install "OpenBoard.Win.exe")).VersionInfo.ProductVersion
            Assert ($exeVersion -eq $nameVersion) "The installed exe says version '$exeVersion', the MSI is $nameVersion."
            $count = (Get-ChildItem $install -Recurse -File | Measure-Object).Count
            Assert ($count -eq $stagedFiles) "Installed $count files, expected $stagedFiles."
        }
        Step "MSI: Start menu shortcut and an Apps entry with the right details" {
            Assert (Test-Path $shortcut) "No Start menu shortcut."
            $entries = @(Get-MsiEntries)
            Assert ($entries.Count -eq 1) "Expected one Apps entry, found $($entries.Count)."
            Assert ($entries[0].Publisher -eq "OpenBoard contributors") "Publisher is '$($entries[0].Publisher)'."
            $script:shippedVersion = [version]$entries[0].DisplayVersion
            Assert ($nameVersion -ne "") "The file name '$($msiFile.Name)' has no x.y.z version."
            Assert ($entries[0].DisplayVersion -eq $nameVersion) "The file name says $nameVersion but the package is version $($entries[0].DisplayVersion)."
        }
        Step "MSI: the installed app starts" { Test-InstalledAppRuns }
        Step "MSI: a newer version upgrades in place (one entry, new version, same files)" {
            $newer = "{0}.{1}.{2}" -f $script:shippedVersion.Major, $script:shippedVersion.Minor, ($script:shippedVersion.Build + 1)
            $msiProject = Join-Path $windows "installer\msi"
            # Start clean: WiX's up-to-date check ignores a changed version and would hand back the old package.
            Remove-Item -LiteralPath (Join-Path $msiProject "bin"), (Join-Path $msiProject "obj") -Recurse -Force -ErrorAction SilentlyContinue
            & dotnet build (Join-Path $msiProject "OpenBoard.Msi.wixproj") -c Release "-p:SourceDir=$($stage.FullName)" "-p:InstallerVersion=$newer" 2>&1 | Out-Null
            $built = Join-Path $msiProject "bin\Release\OpenBoard-Setup.msi"
            Assert (Test-Path $built) "The newer test package was not built."
            $newerMsi = Join-Path ([System.IO.Path]::GetTempPath()) "OpenBoard-$newer-test.msi"
            Copy-Item $built $newerMsi -Force
            $code = Install-Msi $newerMsi
            Assert ($code -eq 0) "Upgrade exited with $code."
            $entries = @(Get-MsiEntries)
            Assert ($entries.Count -eq 1) "Expected one Apps entry after the upgrade, found $($entries.Count)."
            Assert ($entries[0].DisplayVersion -eq $newer) "Version is '$($entries[0].DisplayVersion)', expected $newer."
            $count = (Get-ChildItem $install -Recurse -File | Measure-Object).Count
            Assert ($count -eq $stagedFiles) "$count files after the upgrade, expected $stagedFiles."
            Remove-Item $newerMsi -Force -ErrorAction SilentlyContinue
        }
        Step "MSI: installing an older version over a newer one is refused" {
            $code = Install-Msi $msi
            Assert ($code -ne 0) "The older version installed over the newer one (exit 0)."
            Assert ((@(Get-MsiEntries)[0]).DisplayVersion -ne $script:shippedVersion.ToString()) "The newer version was replaced."
        }
        Step "MSI: uninstall removes the program, shortcut and Apps entry" {
            $entry = @(Get-MsiEntries)[0]
            $code = (Start-Process msiexec.exe -ArgumentList "/x", $entry.PSChildName, "/qn", "/norestart" -Wait -PassThru).ExitCode
            Start-Sleep -Seconds 2
            Assert ($code -eq 0) "msiexec /x exited with $code."
            Assert (-not (Test-Path $install)) "$install is still there."
            Assert (-not (Test-Path $shortcut)) "The Start menu shortcut is still there."
            Assert (@(Get-MsiEntries).Count -eq 0) "The Apps entry is still there."
            Assert (-not (Test-Path "HKCU:\Software\OpenBoard")) "HKCU\Software\OpenBoard is still there."
        }
    }

    Step "Your projects were not touched" {
        Assert ((Get-DataListing) -eq $dataBefore) "The data folder $realData changed."
    }
}
finally {
    # Whatever happened above, do not leave a test copy installed or running.
    Stop-StaleTestApp
    foreach ($entry in @(Get-MsiEntries)) {
        Start-Process msiexec.exe -ArgumentList "/x", $entry.PSChildName, "/qn", "/norestart" -Wait | Out-Null
    }
    $uninstaller = Join-Path $install "unins000.exe"
    if (Test-Path $uninstaller) {
        Start-Process $uninstaller -ArgumentList "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART" -Wait | Out-Null
    }
}

if ($failures.Count -gt 0) { Write-Host "Failed: $($failures -join '; ')"; exit 1 }
Write-Host "Installer checks passed."
