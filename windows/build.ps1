# Builds the Rust core DLL (core + our sync plugin, in full\) and the WinUI app.
# Usage: .\build.ps1            Release build (x64)
#        .\build.ps1 -Debug     Debug Rust + Debug .NET
#        .\build.ps1 -Run       build, then launch the app
#        .\build.ps1 -Arch arm64   Windows on ARM build. Needs the Rust target aarch64-pc-windows-msvc
#                                  and the MSVC ARM64 build tools. Not yet built or run on real hardware.
param(
    [switch]$Debug,
    [switch]$Run,
    [ValidateSet("x64", "arm64")] [string]$Arch = "x64",
    [string]$Version = "",      # package.ps1 passes the release version and date so the exe carries them
    [string]$ReleaseDate = ""
)

$ErrorActionPreference = "Stop"
$here = $PSScriptRoot
$stamp = @()
if ($Version) { $stamp += "-p:Version=$Version" }
if ($ReleaseDate) { $stamp += "-p:OpenBoardReleaseDate=$ReleaseDate" }
$repo = Split-Path $here -Parent
$core = Join-Path $repo "full"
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

# The package builds openboard_full.dll (a library named openboard_core would collide with the core crate's own output).
$dllName = "openboard_core.dll"
$dllSource = Join-Path $rustOutDir "openboard_full.dll"
if (-not (Test-Path $dllSource)) {
    throw "Missing $dllSource — cargo build did not produce the DLL."
}

New-Item -ItemType Directory -Force -Path $runtimeDir | Out-Null
Copy-Item -Force $dllSource (Join-Path $runtimeDir $dllName)
Write-Host "Copied $dllName to $runtimeDir"

# A C function in a plugin crate reaches the DLL only if full\src\lib.rs refers to the crate; without it the build still
# succeeds and the app fails at run time. Load the DLL and look the exports up (x64 build on an x64 PC only).
if (-not $arm) {
    if (-not ('OpenBoardBuild.Native' -as [type])) {
        Add-Type -Namespace OpenBoardBuild -Name Native -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("kernel32", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)] public static extern System.IntPtr LoadLibrary(string path);
[System.Runtime.InteropServices.DllImport("kernel32", CharSet = System.Runtime.InteropServices.CharSet.Ansi)] public static extern System.IntPtr GetProcAddress(System.IntPtr module, string name);
[System.Runtime.InteropServices.DllImport("kernel32")] public static extern bool FreeLibrary(System.IntPtr module);
'@
    }
    $module = [OpenBoardBuild.Native]::LoadLibrary((Join-Path $runtimeDir $dllName))
    if ($module -eq [System.IntPtr]::Zero) { throw "Could not load $dllName from $runtimeDir." }
    $missing = @("openboard_projects_json", "openboard_string_free", "openboard_sync_status", "openboard_sync_server_claim", "openboard_connectors_json") |
        Where-Object { [OpenBoardBuild.Native]::GetProcAddress($module, $_) -eq [System.IntPtr]::Zero }
    # Free it again: a loaded DLL cannot be overwritten by the next build in this PowerShell session.
    [void][OpenBoardBuild.Native]::FreeLibrary($module)
    if ($missing) { throw "$dllName does not export: $($missing -join ', ')." }
}

Write-Host ".NET ($dotnetConfig, $platform)"
# Ship framework-dependent builds even if a local Visual Studio publish profile (ignored by git, selected by the csproj) says SelfContained.
$winProj = Join-Path $here "OpenBoard.Win\OpenBoard.Win.csproj"
Push-Location $here
try {
    if ($arm) {
        # The solution only lists x64, so build the app project directly (it builds the core project it references).
        & dotnet build $winProj -c $dotnetConfig -p:Platform=ARM64 -p:RuntimeIdentifier=$rid -p:OpenBoardNativeRid=$rid -p:SelfContained=false @stamp
    } else {
        & dotnet build OpenBoard.sln -c $dotnetConfig -p:Platform=$platform -p:SelfContained=false @stamp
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
