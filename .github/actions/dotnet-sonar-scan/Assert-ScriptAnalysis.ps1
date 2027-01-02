$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

. "$PSScriptRoot/SonarAnalysis.ps1"
$revision = git rev-parse HEAD
$scripts = @{
    shell = @(git -c core.quotePath=false ls-files -- ':(icase)*.sh' ':(icase)*.bash')
    powershell = @(git -c core.quotePath=false ls-files -- ':(icase)*.ps1' ':(icase)*.psm1' ':(icase)*.psd1')
}
foreach ($language in $scripts.Keys) {
    if (!$scripts[$language].Count) { throw "No tracked $language files found" }
}

$project = [Uri]::EscapeDataString($env:SONAR_PROJECT_KEY)
$branch = [Uri]::EscapeDataString($env:SONAR_BRANCH)
$api = "$env:SONAR_HOST_URL/api"
$request = @{
    MaximumRedirection = 0
    ConnectionTimeoutSeconds = 10
    OperationTimeoutSeconds = 30
}
if ($env:SONAR_TOKEN) {
    $request.Headers = @{ Authorization = "Bearer $env:SONAR_TOKEN" }
}

# The component tree follows the latest branch analysis. Reject stale or concurrent results.
function Get-SonarAnalysisKey {
    $result = Invoke-RestMethod @request -Uri "$api/project_analyses/search?project=$project&branch=$branch&ps=1"
    Get-VerifiedAnalysisKey $result.analyses[0] $revision $env:SONAR_BUILD_STRING
}

$key = Get-SonarAnalysisKey
$indexed = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
$page = 1
do {
    $result = Invoke-RestMethod @request -Uri "$api/components/tree?component=$project&branch=$branch&qualifiers=FIL,UTS&ps=500&p=$page"
    if ($result.paging.pageIndex -ne $page -or $result.paging.pageSize -ne 500) {
        throw 'Invalid Sonar component page'
    }
    foreach ($file in $result.components) {
        if ($file.language -cin $scripts.Keys) { $indexed[$file.path] = $file.language }
    }
    $page++
} while ($result.paging.pageIndex * $result.paging.pageSize -lt $result.paging.total)

if ((Get-SonarAnalysisKey) -cne $key) { throw 'Sonar analysis changed during verification' }
foreach ($language in $scripts.Keys) {
    $paths = $scripts[$language]
    $missing = @($paths | Where-Object { $indexed[$_] -cne $language })
    if ($missing.Count) { throw "Sonar did not index as ${language}: $($missing -join ', ')" }
    Write-Information "Sonar indexed all $($paths.Count) tracked $language files at $revision." -InformationAction Continue
}
