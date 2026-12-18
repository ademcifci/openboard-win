# Runs the app tests inside Windows Sandbox: a clean account, and nothing on your desktop can steal their focus.
#
#   .\tools\test-sandbox.ps1 [-Tests smoke,keys,narrow,seedtwo,corrupt,mcp,installers] [-Debug] [-Keep]
#
# Build first (.\build.ps1, or -Debug); `installers` also needs .\package.ps1 -Version x.y.z -Installer -Msi.
# Unit tests (cargo, xUnit, PresetCheck, BackupCheck) stay on this PC: test-windows.ps1.
# The sandbox window opens and must stay open (not minimised) while the UI tests type into it.
# Shared read-only: this windows\ folder, .NET from Program Files, and your NuGet cache. Logs come back in a temp folder.
param(
    [ValidateSet("smoke", "keys", "narrow", "seedtwo", "corrupt", "mcp", "installers")]
    [string[]]$Tests = @("smoke", "keys", "narrow", "seedtwo", "corrupt", "mcp"),
    [switch]$Debug,
    [switch]$Keep  # leave the sandbox running afterwards, to look around in it
)

$ErrorActionPreference = "Stop"
if ($Debug) { throw "Debug builds are too slow for the VM UI tests (smoke self-test times out, keys says 'Board not shown'). Build Release with .\build.ps1 and run without -Debug." }
$windows = Split-Path $PSScriptRoot -Parent
$configuration = if ($Debug) { "Debug" } else { "Release" }
$ui = Join-Path $windows "OpenBoard.Win\bin\x64\$configuration\net10.0-windows10.0.26100.0\win-x64\OpenBoard.Win.exe"
if (-not (Test-Path $ui)) { throw "Build first (.\build.ps1): $ui" }
if (-not (Get-Command wsb.exe -ErrorAction SilentlyContinue)) { throw "Windows Sandbox (wsb.exe) is not installed." }

$results = Join-Path ([IO.Path]::GetTempPath()) ("openboard-sandbox-" + (Get-Date -Format "yyyyMMdd-HHmmss"))
New-Item -ItemType Directory $results | Out-Null
$nuget = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE ".nuget\packages" }

function Get-Mapped([string]$hostPath, [string]$sandboxPath, [bool]$readOnly) {
    $h = [Security.SecurityElement]::Escape($hostPath)
    "<MappedFolder><HostFolder>$h</HostFolder><SandboxFolder>$sandboxPath</SandboxFolder><ReadOnly>$($readOnly.ToString().ToLower())</ReadOnly></MappedFolder>"
}
$config = "<Configuration><MappedFolders>" +
    (Get-Mapped $windows "C:\ob\src" $true) +
    (Get-Mapped (Join-Path $env:ProgramFiles "dotnet") "C:\Program Files\dotnet" $true) +
    (Get-Mapped $nuget "C:\ob\nuget" $true) +
    (Get-Mapped $results "C:\ob-results" $false) +
    "</MappedFolders></Configuration>"

function Invoke-Guest([string]$arguments) {
    $command = "powershell -NoProfile -ExecutionPolicy Bypass -File C:\ob\src\tools\sandbox-guest.ps1 $arguments"
    if ($Debug) { $command += " -Debug" }
    $ErrorActionPreference = "Continue"  # wsb writes failures to stderr; 5.1 would make that a terminating error
    $json = & wsb exec --id $script:id -c $command -r ExistingLogin --raw 2>&1
    if ($LASTEXITCODE -ne 0) { if ($arguments -ne "-Ping") { Write-Host ($json | Out-String) }; return 99 }
    ($json | Out-String | ConvertFrom-Json).ExitCode
}

Write-Host "Starting Windows Sandbox..."
$script:id = (& wsb start --config $config --raw | Out-String | ConvertFrom-Json).Id
if (-not $script:id) { throw "Windows Sandbox did not start (is one already running? wsb list)." }
$failed = @()
try {
    # The UI tests need a signed-in desktop, which exists once the sandbox window is connected.
    Start-Process wsb.exe -ArgumentList "connect", "--id", $script:id
    $ready = $false
    for ($i = 0; $i -lt 60 -and -not $ready; $i++) {
        Start-Sleep -Seconds 2
        $ready = (Invoke-Guest "-Ping") -eq 0
    }
    if (-not $ready) { throw "The sandbox desktop did not sign in within 2 minutes." }

    Write-Host "Copying the build into the sandbox..."
    if ((Invoke-Guest "-Setup") -ne 0) { throw "Sandbox setup failed; see $results\setup.log" }

    foreach ($test in $Tests) {
        Write-Host "Running $test..."
        $code = Invoke-Guest "-Test $test"
        $log = Join-Path $results "$test.log"
        if (Test-Path $log) { Get-Content $log | Select-String -Pattern "^(PASS|FAIL|SKIP)|^\s{2}\S" | ForEach-Object { Write-Host "  $($_.Line)" } }
        if ($code -eq 0) { Write-Host "PASS $test" } else { Write-Host "FAIL $test (exit $code)"; $failed += $test }
    }
} finally {
    if ($Keep) { Write-Host "Sandbox left running: wsb stop --id $script:id" }
    else { & wsb stop --id $script:id 2>&1 | Out-Null }
}

Write-Host "Logs: $results"
if ($failed.Count) { Write-Host "Failed: $($failed -join ', ')"; exit 1 }
Write-Host "All sandbox tests passed."
exit 0
