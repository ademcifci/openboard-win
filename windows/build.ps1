# Builds the Rust core DLL and the WinUI app.
# Usage: .\build.ps1            Release build (x64)
#        .\build.ps1 -Debug     Debug Rust + Debug .NET
#        .\build.ps1 -Run       build, then launch the app
#        .\build.ps1 -Arch arm64   Windows on ARM build. Needs the Rust target aarch64-pc-windows-msvc
#                                  and the MSVC ARM64 build tools. Not yet built or run on real hardware.
param(
    [switch]$Debug,
    [switch]$Run,
    [ValidateSet("x64", "arm64")] [string]$Arch = "x64"
)

$ErrorActionPreference = "Stop"
$here = $PSScriptRoot
$repo = Split-Path $here -Parent
$core = Join-Path $repo "core"
$env:CARGO_TARGET_DIR = Join-Path $core "target"
$arm = $Arch -eq "arm64"
$rid = if ($arm) { "win-arm64" } else { "win-x64" }
$platform = if ($arm) { "ARM64" } else { "x64" }
$rustTarget = if ($arm) { "aarch64-pc-windows-msvc" } else { $null }
$runtimeDir = Join-Path $here "runtimes\$rid\native"

$rustProfile = if ($Debug) { "dev" } else { "release" }
$rustOutput = if ($Debug) { "debug" } else { "release" }
$dotnetConfig = if ($Debug) { "Debug" } else { "Release" }
# sync-net: sync between PCs (iroh); sync-http-client: and with an HTTP sync server. The core default build has none of it; the app and openboard.exe ship with both.
$cargoArgs = if ($Debug) { @("build", "--lib", "--bin", "openboard", "--features", "sync-net,sync-http-client") } else { @("build", "--release", "--lib", "--bin", "openboard", "--features", "sync-net,sync-http-client") }
# Cargo puts cross-target output under target\<triple>\; the host target stays at target\<profile>\.
$rustOutDir = Join-Path $core "target"
if ($rustTarget) {
    $cargoArgs += @("--target", $rustTarget)
    $rustOutDir = Join-Path $rustOutDir $rustTarget
}
$rustOutDir = Join-Path $rustOutDir $rustOutput

Write-Host "Rust core ($rustProfile)"
Push-Location $core
try {
    # Cargo writes progress to stderr; do not treat that as a PowerShell error.
    $prevEap = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    & cargo @cargoArgs
    $ErrorActionPreference = $prevEap
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
} finally {
    Pop-Location
}

$dllName = "openboard_core.dll"
$dllSource = Join-Path $rustOutDir $dllName
if (-not (Test-Path $dllSource)) {
    throw "Missing $dllSource — cargo build did not produce the DLL."
}

New-Item -ItemType Directory -Force -Path $runtimeDir | Out-Null
Copy-Item -Force $dllSource (Join-Path $runtimeDir $dllName)
Write-Host "Copied $dllName to $runtimeDir"

Write-Host ".NET ($dotnetConfig, $platform)"
# Ship framework-dependent builds even if a local Visual Studio publish profile (ignored by git, selected by the csproj) says SelfContained.
$winProj = Join-Path $here "OpenBoard.Win\OpenBoard.Win.csproj"
Push-Location $here
try {
    if ($arm) {
        # The solution only lists x64, so build the app project directly (it builds the core project it references).
        & dotnet build $winProj -c $dotnetConfig -p:Platform=ARM64 -p:RuntimeIdentifier=$rid -p:OpenBoardNativeRid=$rid -p:SelfContained=false
    } else {
        & dotnet build OpenBoard.sln -c $dotnetConfig -p:Platform=$platform -p:SelfContained=false
    }
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $cliExe = Join-Path $rustOutDir "openboard.exe"
    if (Test-Path $cliExe) {
        $outRoot = Join-Path $here "OpenBoard.Win\bin\$platform\$dotnetConfig\net10.0-windows10.0.26100.0"
        $appExe = Get-ChildItem -Path $outRoot -Recurse -Filter "OpenBoard.Win.exe" -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($appExe) {
            Copy-Item -Force $cliExe (Join-Path $appExe.DirectoryName "openboard.exe")
            Write-Host "Copied openboard.exe next to OpenBoard.Win.exe"
        }
    }

    if ($Run) {
        $outRoot = Join-Path $here "OpenBoard.Win\bin\$platform\$dotnetConfig\net10.0-windows10.0.26100.0"
        $exe = Get-ChildItem -Path $outRoot -Recurse -Filter "OpenBoard.Win.exe" -ErrorAction SilentlyContinue | Select-Object -First 1
        if (-not $exe) {
            throw "Built app not found under $outRoot — expected OpenBoard.Win.exe."
        }
        Write-Host "Launching $($exe.FullName)"
        Start-Process -FilePath $exe.FullName -WorkingDirectory $exe.DirectoryName
    }
} finally {
    Pop-Location
}
