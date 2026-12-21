# Runs inside Windows Sandbox; started by test-sandbox.ps1, not by hand.
#   -Setup      copies the shared, read-only windows\ folder to C:\ob\windows (source and one build only)
#   -Test name  runs one test script there, with its log in C:\ob-results\<name>.log
param([switch]$Setup, [string]$Test, [switch]$Debug, [switch]$Ping, [string]$Only)
if ($Ping) { exit 0 }  # the host waits for this to succeed: the desktop is signed in

$src = "C:\ob\src"
$windows = "C:\ob\windows"
$results = "C:\ob-results"
$configuration = if ($Debug) { "Debug" } else { "Release" }
# .NET is the host's copy, shared in rather than installed, so it is not on PATH yet.
$env:PATH = "C:\Program Files\dotnet;$env:PATH"

if ($Setup) {
    Start-Transcript (Join-Path $results "setup.log") | Out-Null
    # Builds of the helper tools happen here, never in the host's folder; old builds and installers stay behind.
    robocopy $src $windows /E /XD bin obj dist .vs /NFL /NDL /NJH /NJS /NP | Out-Null
    $build = "OpenBoard.Win\bin\x64\$configuration"
    robocopy (Join-Path $src $build) (Join-Path $windows $build) /E /NFL /NDL /NJH /NJS /NP | Out-Null
    # win-installers.ps1 uses the newest staged folder, OpenBoard-Setup.exe and the newest msi.
    $dist = Join-Path $src "dist"
    if (Test-Path $dist) {
        $stage = Get-ChildItem $dist -Directory -Filter "OpenBoard-*-win-x64" | Sort-Object LastWriteTime -Descending | Select-Object -First 1
        $msi = Get-ChildItem $dist -Filter "OpenBoard-*-win-x64.msi" | Sort-Object LastWriteTime -Descending | Select-Object -First 1
        if ($stage) { robocopy $stage.FullName (Join-Path $windows "dist\$($stage.Name)") /E /NFL /NDL /NJH /NJS /NP | Out-Null }
        if ($msi) { Copy-Item $msi.FullName (Join-Path $windows "dist") }
        $exe = Join-Path $dist "OpenBoard-Setup.exe"
        if (Test-Path $exe) { Copy-Item $exe (Join-Path $windows "dist") }
    }
    # The host's NuGet cache is shared read-only: restore takes packages from it and downloads only what is missing.
    # Only in Windows Sandbox, where the cache is shared in; the VM downloads packages itself.
    if (Test-Path "C:\ob\nuget") {
        @'
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <fallbackPackageFolders><add key="host" value="C:\ob\nuget" /></fallbackPackageFolders>
</configuration>
'@ | Set-Content -Encoding utf8 "C:\ob\NuGet.Config"
    }
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
    & dotnet --version
    Stop-Transcript | Out-Null
    exit $(if (Test-Path (Join-Path $windows "$build")) { 0 } else { 1 })
}

$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$env:DOTNET_NOLOGO = "1"
$tools = Join-Path $windows "tools"
$global:LASTEXITCODE = 0
. "$tools\test-log.ps1"
$env:OPENBOARD_TEST_STEPS = Join-Path $results "$Test.steps.jsonl"  # one JSON line per finished step; test-vm.ps1 reads it
Start-Transcript (Join-Path $results "$Test.log") | Out-Null
try {
    switch ($Test) {
        "smoke" { & "$tools\win-smoke.ps1" -NoBuild -Debug:$Debug }
        "keys" { & "$tools\win-keys.ps1" -Debug:$Debug -Only $Only }
        "narrow" { & "$tools\win-keys.ps1" -Narrow -Debug:$Debug -Only $Only }
        "seedtwo" { & "$tools\win-keys.ps1" -SeedTwo -Debug:$Debug -Only $Only }
        "corrupt" { & "$tools\win-corrupt-store.ps1" -Debug:$Debug }
        "mcp" { & "$tools\win-mcp-smoke.ps1" -Debug:$Debug }
        "installers" { & "$tools\win-installers.ps1" }
        default { throw "Unknown test '$Test'." }
    }
    $code = $LASTEXITCODE
} catch {
    Write-Host "FAIL $Test`n  $($_.Exception.Message)"
    $script:StepNo = @(Get-Content $env:OPENBOARD_TEST_STEPS -ErrorAction SilentlyContinue).Count
    Write-StepRecord "(suite stopped)" "FAIL" (Get-Date) 0 $false $null $_.Exception.Message
    $code = 1
}
Stop-Transcript | Out-Null
# The test scripts leave their detailed logs in temp folders, which vanish with the sandbox.
$keep = Join-Path $results "$Test-files"
New-Item -ItemType Directory -Force $keep | Out-Null
Copy-Item (Join-Path ([IO.Path]::GetTempPath()) "OpenBoard-*.log") $keep -ErrorAction SilentlyContinue
Get-ChildItem ([IO.Path]::GetTempPath()) -Directory -Filter "openboard-*" | ForEach-Object {
    robocopy $_.FullName (Join-Path $keep $_.Name) *.log *.txt *.png /S /NFL /NDL /NJH /NJS /NP | Out-Null
}
exit $code
