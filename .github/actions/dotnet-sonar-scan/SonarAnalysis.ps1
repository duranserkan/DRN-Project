function Get-VerifiedAnalysisKey($Analysis, [string]$Revision, [string]$BuildString) {
    if ([string]::IsNullOrWhiteSpace($BuildString) -or !$Analysis.key -or
        $Analysis.revision -cne $Revision -or $Analysis.buildString -cne $BuildString) {
        throw "Expected Sonar submission $BuildString for $Revision"
    }
    return $Analysis.key
}
