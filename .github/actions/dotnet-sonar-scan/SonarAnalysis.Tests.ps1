$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/SonarAnalysis.ps1"

$analysis = @{ key = 'analysis-1'; revision = 'abc'; buildString = 'github-7-1-first' }
if ((Get-VerifiedAnalysisKey $analysis 'abc' 'github-7-1-first') -cne 'analysis-1') {
    throw 'Expected the submitted Sonar analysis key'
}

function Assert-RejectedAnalysis($Result, [string]$Expected) {
    try { $null = Get-VerifiedAnalysisKey $Result 'abc' $Expected }
    catch {
        if ($_.Exception.Message -notlike 'Expected Sonar submission *') { throw }
        return
    }
    throw 'Accepted an unrelated Sonar analysis'
}

# Two submissions can have the same branch, revision and even run attempt.
Assert-RejectedAnalysis $analysis 'github-7-1-second'
Assert-RejectedAnalysis $analysis 'github-7-2-retry'
$analysis.Remove('buildString')
Assert-RejectedAnalysis $analysis 'github-7-1-first'
Assert-RejectedAnalysis $analysis ''
