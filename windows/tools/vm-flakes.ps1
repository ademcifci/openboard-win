# Which VM test steps fail or need a retry, from the history that test-vm.ps1 appends to after every suite run.
#
#   .\tools\vm-flakes.ps1 [-Last 20] [-Path file] [-Check]
#
# Per suite the last N runs are counted; only steps with a failure or a retried pass are listed. -Check tests the grouping (no VM, no history needed).
param(
    [int]$Last = 20,
    [string]$Path = (Join-Path $env:LOCALAPPDATA "OpenBoard-dev\vm-history.jsonl"),
    [switch]$Check
)

function Get-FlakeRows($records, [int]$last) {
    $rows = @()
    foreach ($suite in @($records | ForEach-Object { $_.suite } | Select-Object -Unique)) {
        $runs = @($records | Where-Object { $_.suite -eq $suite } | Select-Object -Last $last)
        $steps = @($runs | ForEach-Object { $run = $_; @($run.steps) | ForEach-Object { [pscustomobject]@{ run = $run; step = $_ } } })
        foreach ($name in @($steps | ForEach-Object { $_.step.name } | Select-Object -Unique)) {
            $mine = @($steps | Where-Object { $_.step.name -eq $name })
            $failed = @($mine | Where-Object { $_.step.status -eq "FAIL" })
            $retried = @($mine | Where-Object { $_.step.status -ne "FAIL" -and $_.step.retried })
            if (-not $failed.Count -and -not $retried.Count) { continue }
            $lastFail = $failed | Select-Object -Last 1
            $rows += [pscustomobject]@{
                Suite = $suite; Step = $name; Runs = $mine.Count; Failures = $failed.Count; RetriedPasses = $retried.Count
                LastFailure = $(if ($lastFail) { "$($lastFail.run.started): $($lastFail.step.error)" } else { "" })
            }
        }
    }
    $rows
}

if ($Check) {
    function New-Record($started, $a, $b) {
        [pscustomobject]@{ suite = "keys"; started = $started; steps = @(
            [pscustomobject]@{ name = "A"; status = $a; retried = $false; error = $(if ($a -eq "FAIL") { "boom" } else { $null }) },
            [pscustomobject]@{ name = "B"; status = "PASS"; retried = $b; error = $null },
            [pscustomobject]@{ name = "C"; status = "PASS"; retried = $false; error = $null }) }
    }
    $rows = @(Get-FlakeRows @((New-Record "d1" "PASS" $false), (New-Record "d2" "FAIL" $true), (New-Record "d3" "PASS" $false)) 20)
    $a = $rows | Where-Object Step -eq "A"; $b = $rows | Where-Object Step -eq "B"
    if ($rows.Count -ne 2 -or $a.Runs -ne 3 -or $a.Failures -ne 1 -or $a.LastFailure -ne "d2: boom" -or $b.RetriedPasses -ne 1 -or $b.Failures -ne 0) { throw "vm-flakes check failed" }
    if (@(Get-FlakeRows @((New-Record "d1" "FAIL" $false), (New-Record "d2" "PASS" $false)) 1).Count) { throw "vm-flakes check failed: -Last 1 must drop the old failure" }
    Write-Host "vm-flakes check passed."
    return
}

if (-not (Test-Path $Path)) { Write-Host "No history yet: $Path"; return }
$records = @(Get-Content $Path | Where-Object { $_ } | ForEach-Object { $_ | ConvertFrom-Json })
$rows = @(Get-FlakeRows $records $Last)
if (-not $rows.Count) { Write-Host "No failed or retried steps in the last $Last runs of each suite."; return }
$rows | Sort-Object Failures, RetriedPasses -Descending | Format-Table Suite, Step, Runs, Failures, RetriedPasses, LastFailure -AutoSize -Wrap
