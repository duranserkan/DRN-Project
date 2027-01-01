$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/PlaywrightGate.ps1"

function Assert-Rejected([scriptblock]$Case, [string]$Reason) {
    try {
        & $Case
    } catch {
        if ($_.Exception.Message -notlike "*$Reason*") { throw }
        return
    }
    throw "Expected rejection for $Reason"
}

# These fixtures run in their own step and never contact GitHub.
Assert-Rejected { Read-RunAttemptJobs '{"total_count":2,"jobs":[{}]}' } 'Incomplete'
Assert-Rejected { Read-RunAttemptJobs '{"total_count":1,"jobs":{}}' } 'Incomplete'
Assert-Rejected { Read-RunAttemptJobs '{"total_count":1,"jobs":[]}' } 'Incomplete'
Assert-Rejected { Read-RunAttemptJobs '{"total_count":"0","jobs":[]}' } 'Incomplete'
$env:GITHUB_SHA = 'abc123'
$env:GITHUB_RUN_ID = '101'
$env:GITHUB_RUN_ATTEMPT = '2'
$env:GITHUB_REF_TYPE = 'branch'
$marker = @{ name = 'Require both Playwright suites (LCOV 321)'; conclusion = 'success' }
$gate = @{
    name = 'playwright / required'
    head_sha = 'abc123'
    run_id = 101
    run_attempt = 2
    status = 'completed'
    conclusion = 'success'
    steps = @($marker)
}
$nested = $gate.Clone()
$nested.name = 'validate / playwright / required'
if ((Get-PlaywrightCoverageId $gate branch) -cne '321') { throw 'Master handoff failed' }
if ((Get-PlaywrightCoverageId $nested tag) -cne '321') { throw 'Release handoff failed' }
if (Get-PlaywrightCoverageId $nested branch) { throw 'Unexpected caller accepted' }
Assert-Rejected { Get-PlaywrightCoverageId @($gate, $gate) branch } 'Ambiguous'

foreach ($field in 'head_sha', 'run_id', 'run_attempt') {
    $stale = $gate.Clone()
    $stale[$field] = '0'
    Assert-Rejected { Get-PlaywrightCoverageId $stale branch } 'different commit, run or attempt'
}
foreach ($result in 'failure', 'cancelled', 'skipped') {
    $failed = $gate.Clone()
    $failed.conclusion = $result
    Assert-Rejected { Get-PlaywrightCoverageId $failed branch } 'did not succeed'
}
$invalid = $gate.Clone()
$invalid.steps = @($marker, $marker)
Assert-Rejected { Get-PlaywrightCoverageId $invalid branch } 'one verified'
$invalid.steps = @(@{ name = 'Unexpected (LCOV 321)'; conclusion = 'success' })
Assert-Rejected { Get-PlaywrightCoverageId $invalid branch } 'one verified'
$invalid.steps = @(@{ name = 'Require both Playwright suites (LCOV 0)'; conclusion = 'success' })
Assert-Rejected { Get-PlaywrightCoverageId $invalid branch } 'one verified'
$invalid.steps = @(@{ name = $marker.name; conclusion = 'skipped' })
Assert-Rejected { Get-PlaywrightCoverageId $invalid branch } 'one verified'
$pending = $gate.Clone()
$pending.status = 'in_progress'
if (Get-PlaywrightCoverageId $pending branch) { throw 'Unfinished gate accepted' }

$start = [DateTimeOffset]'2027-01-01T00:00:00Z'
if ((Get-PlaywrightDeadline $start $start.AddMinutes(1)) -ne $start.AddMinutes(43)) { throw 'Wait cap lost' }
if ((Get-PlaywrightDeadline $start $start.AddMinutes(5)) -ne $start.AddMinutes(45)) { throw 'Reserve lost' }
Assert-Rejected { Get-RemainingSeconds $start $start } 'time budget'

# Exercise API timestamps and delayed startup without sleeping or contacting GitHub.
$env:GITHUB_API_URL = 'https://api.github.com'
$env:GITHUB_REPOSITORY = 'owner/project'
$env:CHECK_RUN_ID = '123'
$sonar = Read-RunAttemptJobs '{
    "total_count": 1,
    "jobs": [{
        "head_sha": "abc123", "run_id": 101, "run_attempt": 2,
        "check_run_url": "https://api.github.com/repos/owner/project/check-runs/123",
        "started_at": "2025-01-01T00:00:00Z"
    }]
}'
$requestedAt = [DateTimeOffset]::UtcNow
$expectedDeadline = $requestedAt.AddSeconds(90)
$replies = [Collections.Queue]::new()
function Get-RunAttemptJobs([DateTimeOffset]$Deadline) {
    if ($expectedDeadline -and $Deadline -ne $expectedDeadline) { throw 'Changed the startup deadline' }
    return $replies.Dequeue()
}
function Start-Sleep([int]$Seconds) {
    if ($Seconds -lt 1 -or $Seconds -gt 3) { throw 'Unexpected startup retry delay' }
}

$queued = $sonar.PSObject.Copy()
$queued.started_at = $null
$emptyPage = Read-RunAttemptJobs '{"total_count":0,"jobs":[]}'
$replies.Enqueue($emptyPage)
$replies.Enqueue($gate)
$replies.Enqueue($queued)
$replies.Enqueue($sonar)
if ((Get-SonarStart $requestedAt) -ne [DateTimeOffset]'2025-01-01T00:00:00Z') { throw 'Missing Sonar start' }

$replies.Enqueue(@($sonar, $sonar))
Assert-Rejected { Get-SonarStart $requestedAt } 'Ambiguous Sonar'
$foreign = $sonar.PSObject.Copy()
$foreign.check_run_url = 'https://api.github.com/repos/other/project/check-runs/123'
$replies.Enqueue($foreign)
Assert-Rejected { Get-SonarStart $requestedAt } 'Invalid Sonar check run URL'
$stale = $sonar.PSObject.Copy()
$stale.run_attempt = 1
$replies.Enqueue($stale)
Assert-Rejected { Get-SonarStart $requestedAt } 'different commit, run or attempt'
foreach ($time in 'invalid', [DateTime]::UtcNow.AddHours(1)) {
    $invalid = $sonar.PSObject.Copy()
    $invalid.started_at = $time
    $replies.Enqueue($invalid)
    Assert-Rejected { Get-SonarStart $requestedAt } 'Invalid Sonar job start time'
}

# A completed first response must still respect each deadline.
$expectedDeadline = $requestedAt
$replies.Enqueue($sonar)
Assert-Rejected { Get-SonarStart $requestedAt.AddSeconds(-90) } 'time budget'
$expectedDeadline = $null
$replies.Enqueue($emptyPage)
Assert-Rejected { Wait-PlaywrightCoverage ([DateTimeOffset]::UtcNow) } 'Empty run attempt'
$replies.Enqueue($gate)
Assert-Rejected { Wait-PlaywrightCoverage ([DateTimeOffset]::UtcNow.AddMinutes(-46)) } 'time budget'
