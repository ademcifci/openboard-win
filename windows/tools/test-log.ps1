# Shared by win-keys.ps1 and win-installers.ps1 (dot-source it): timing, a result line and one JSON record per finished step.
#
# The line stays "PASS name" / "FAIL name" + indented message (the host scripts match those prefixes); the timing is only
# a suffix at the END of the line. When OPENBOARD_TEST_STEPS names a file (sandbox-guest.ps1 sets it), each step also
# appends one JSON line there, which test-vm.ps1 reads while the suite runs.

$script:StepNo = 0
$script:StepSkipped = $null

function Get-StepSuffix([long] $ms, [DateTime] $finished = (Get-Date)) {
    " [{0:0.0} s @{1:HH:mm:ss}]" -f ($ms / 1000), $finished
}

# Appends one record. Never throws: logging must not fail a test. The host may be reading the file, so retry a few times.
function Write-StepRecord([string] $name, [string] $status, [DateTime] $started, [long] $ms, [bool] $retried = $false,
                          [string] $retryReason, [string] $err, [string] $at, [string] $diag) {
    $path = $env:OPENBOARD_TEST_STEPS
    if (-not $path) { return }
    try {
        $script:StepNo++
        $line = ConvertTo-Json -Compress -InputObject ([ordered]@{
            suite = ([IO.Path]::GetFileName($path) -replace '\.steps\.jsonl$', ''); n = $script:StepNo; name = $name; status = $status
            started = $started.ToString("s"); ms = $ms; retried = $retried
            retryReason = $(if ($retryReason) { $retryReason } else { $null }); error = $(if ($err) { $err } else { $null })
            at = $(if ($at) { $at } else { $null }); diag = $(if ($diag) { $diag } else { $null })
        })
        for ($i = 0; $i -lt 3; $i++) {
            try { [IO.File]::AppendAllText($path, "$line`n", (New-Object Text.UTF8Encoding($false))); return } catch { Start-Sleep -Milliseconds 100 }
        }
    } catch { }
}

# A step that cannot run here: prints the usual "  SKIP: ..." line and records the step as SKIP (the line stays "PASS name").
function Skip-Step([string] $reason) {
    Write-Host "  SKIP: $reason"
    $script:StepSkipped = $reason
}

# Prints the result line (+ indented message and where it failed) and writes the record. $failure is the ErrorRecord, or $null for a pass.
function Complete-Step([string] $name, [DateTime] $started, [Diagnostics.Stopwatch] $watch, $failure, [bool] $retried = $false,
                       [string] $retryReason, [string] $diag) {
    $ms = $watch.ElapsedMilliseconds
    $suffix = Get-StepSuffix $ms
    if (-not $failure) {
        $tag = $(if ($retried) { " (retried)" } else { "" })
        $status = $(if ($script:StepSkipped) { "SKIP" } else { "PASS" })
        Write-Host "PASS $name$tag$suffix"
        Write-StepRecord $name $status $started $ms $retried $retryReason $null $null $null
        return
    }
    $msg = $failure.Exception.Message
    $at = ""
    $first = @("$($failure.ScriptStackTrace)" -split "`r?`n" | Where-Object { $_ })[0]
    if ($first -match '^at (.+?), (.+?): line (\d+)') { $at = "at $($Matches[1]), $([IO.Path]::GetFileName($Matches[2])): line $($Matches[3])" }
    elseif ($first) { $at = $first.Trim() }
    $where = (@($at, $diag) | Where-Object { $_ }) -join " | "
    Write-Host "FAIL $name$suffix`n  $msg"
    if ($where) { Write-Host "  $where" }
    Write-StepRecord $name "FAIL" $started $ms $retried $retryReason $msg $at $diag
}
