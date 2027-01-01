# Both Sonar jobs allow 60 minutes. Leave 5 for import and analysis and 10 for the quality gate.
function Get-PlaywrightDeadline([DateTimeOffset]$SonarStart, [DateTimeOffset]$JoinStart) {
    $reserve = $SonarStart.AddMinutes(45)
    $limit = $JoinStart.AddMinutes(42)
    if ($limit -lt $reserve) { return $limit }
    return $reserve
}

function Get-RemainingSeconds([DateTimeOffset]$Deadline, [DateTimeOffset]$Now = [DateTimeOffset]::UtcNow) {
    if ($Now -ge $Deadline) { throw 'Playwright gate exceeded the Sonar time budget' }
    return [int][Math]::Floor(($Deadline - $Now).TotalSeconds)
}

function Read-RunAttemptJobs($Response) {
    $page = $Response | ConvertFrom-Json
    if ($page.jobs -isnot [array] -or ($page.total_count -isnot [long] -and $page.total_count -isnot [int]) -or
        $page.total_count -ne $page.jobs.Count) {
        throw 'Incomplete run attempt job list'
    }
    return $page.jobs
}

function Get-RunAttemptJobs([DateTimeOffset]$Deadline) {
    $path = "repos/$env:GITHUB_REPOSITORY/actions/runs/$env:GITHUB_RUN_ID/attempts/$env:GITHUB_RUN_ATTEMPT/jobs?per_page=100"
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        # Bound the complete HTTP exchange, including any server-requested backoff.
        $seconds = [Math]::Min(30, (Get-RemainingSeconds $Deadline))
        if (!$seconds) { throw 'No time left to query the Playwright gate' }
        $response = timeout --signal=KILL $seconds gh api $path --hostname ([Uri]$env:GITHUB_SERVER_URL).Host
        if ($LASTEXITCODE -eq 0) { return Read-RunAttemptJobs $response }
        if ($attempt -eq 3 -or (Get-RemainingSeconds $Deadline) -lt 2) { throw 'Cannot read the current run attempt' }
        Start-Sleep -Seconds 1
    }
}

function Assert-CurrentJob($Job, [string]$Name) {
    if ($Job.head_sha -cne $env:GITHUB_SHA -or [string]$Job.run_id -cne $env:GITHUB_RUN_ID -or
        [string]$Job.run_attempt -cne $env:GITHUB_RUN_ATTEMPT) {
        throw "$Name belongs to a different commit, run or attempt"
    }
}

function Get-SonarStart([DateTimeOffset]$RequestedAt = [DateTimeOffset]::UtcNow) {
    if ($env:CHECK_RUN_ID -cnotmatch '\A[1-9][0-9]*\z') { throw 'Missing or invalid Sonar check run ID' }
    $deadline = $RequestedAt.AddSeconds(90)
    $checkUrl = "$env:GITHUB_API_URL/repos/$env:GITHUB_REPOSITORY/check-runs/$env:CHECK_RUN_ID"
    while ($true) {
        $jobs = Get-RunAttemptJobs $deadline
        $remaining = Get-RemainingSeconds $deadline
        $scan = @($jobs | Where-Object { $_.check_run_url -like "*/check-runs/$env:CHECK_RUN_ID" })
        if ($scan.Count -gt 1) { throw 'Ambiguous Sonar check run' }
        if ($scan.Count) {
            if ($scan[0].check_run_url -isnot [string] -or $scan[0].check_run_url -ne $checkUrl) {
                throw 'Invalid Sonar check run URL'
            }
            Assert-CurrentJob $scan[0] 'Sonar job'
            $start = $scan[0].started_at
            if ($null -ne $start) {
                # ConvertFrom-Json parses GitHub's UTC timestamps as DateTime values.
                if ($start -isnot [DateTime] -or $start.Kind -eq [DateTimeKind]::Unspecified -or
                    $start.ToUniversalTime() -gt [DateTime]::UtcNow) {
                    throw 'Invalid Sonar job start time'
                }
                return [DateTimeOffset]$start
            }
        }
        # The check or its start time may not yet be visible in the jobs API.
        if ($remaining -lt 2) { throw 'Cannot determine the Sonar job start time' }
        Start-Sleep -Seconds ([Math]::Min(3, $remaining - 1))
    }
}

function Get-PlaywrightCoverageId($Jobs, [string]$RefType) {
    $name = if ($RefType -ceq 'tag') { 'validate / playwright / required' } else { 'playwright / required' }
    $gates = @($Jobs | Where-Object { $_.name -ceq $name })
    if (!$gates.Count) { return }
    if ($gates.Count -ne 1) { throw 'Ambiguous Playwright gate' }
    $gate = $gates[0]
    Assert-CurrentJob $gate 'Playwright gate'
    if ($gate.status -cne 'completed') { return }
    if ($gate.conclusion -cne 'success') { throw "Playwright gate did not succeed: $($gate.conclusion)" }

    $ids = @(foreach ($step in $gate.steps) {
        if ($step.conclusion -ceq 'success' -and
            $step.name -cmatch '\ARequire both Playwright suites \(LCOV ([1-9][0-9]*)\)\z') {
            $Matches[1]
        }
    })
    if ($ids.Count -ne 1) { throw 'Expected one verified Playwright coverage artifact ID' }
    return $ids[0]
}

function Wait-PlaywrightCoverage([DateTimeOffset]$SonarStart) {
    $started = [DateTimeOffset]::UtcNow
    $deadline = Get-PlaywrightDeadline $SonarStart $started
    $delay = 2
    while ($true) {
        $jobs = Get-RunAttemptJobs $deadline
        if (!$jobs) { throw 'Empty run attempt job list after Sonar startup' }
        $id = Get-PlaywrightCoverageId $jobs $env:GITHUB_REF_TYPE
        # Even an already-complete gate can arrive after the deadline.
        $remaining = Get-RemainingSeconds $deadline
        if ($id) {
            Write-Host "Playwright coverage artifact $id ready after $([DateTimeOffset]::UtcNow - $started)"
            return $id
        }
        if ($remaining -lt 2) { throw 'No time left to retry the Playwright gate' }
        if ($delay -eq 2) { Write-Host "Waiting for the Playwright gate in attempt $env:GITHUB_RUN_ATTEMPT until $deadline" }
        Start-Sleep -Seconds ([Math]::Min($delay, $remaining - 1))
        $delay = [Math]::Min(15, $delay * 2)
    }
}
