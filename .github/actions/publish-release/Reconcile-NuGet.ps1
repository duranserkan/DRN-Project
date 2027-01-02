$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
# Local validation and registry tools must never inherit the publishing key.
$nugetApiKey = $env:NUGET_API_KEY
$privateKey = $env:NUGET_PRIVATE_PUBLISH_KEY
$nugetReadToken = $env:NUGET_READ_TOKEN
$privateRoot = $env:NUGET_PRIVATE_ROOT
$env:NUGET_API_KEY = $null
$env:NUGET_PRIVATE_PUBLISH_KEY = $null
$env:NUGET_READ_TOKEN = $null
$env:NUGET_PRIVATE_ROOT = $null
. "$PSScriptRoot/NuGetPolicy.ps1"
. "$PSScriptRoot/NuGetArchive.ps1"

$policy = Read-NuGetPolicy
Assert-NuGetPolicy $policy $privateRoot
if ($env:PRIVATE_REPOSITORY -ine [string]($policy.provider -ceq 'private-immutable')) {
    throw 'Publication policy and repository visibility disagree'
}
if ($policy.provider -ceq 'private-immutable') {
    if ($nugetApiKey) { throw 'Unexpected public publishing key' }
    $nugetApiKey = $privateKey
} elseif ($nugetReadToken -or $privateKey) { throw 'Unexpected private credentials' }
$version = $env:RELEASE_VERSION
if ($env:GITHUB_EVENT_NAME -cne 'push' -or
    $version -cnotmatch '\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-preview[0-9]{3})?\z' -or
    $env:GITHUB_REF -cne "refs/tags/$($policy.tagPrefix)$version") {
    throw 'Package version does not match the release tag'
}

$root = Join-Path $env:GITHUB_WORKSPACE 'artifacts/packages'
$releaseModules = @($policy.modules.Keys)
. "$PSScriptRoot/NuGetRegistry.ps1"

# Keep private package names out of action outputs, the recovery inventory and status messages.
function Get-InventoryBase([string]$Module) {
    if ($policy.provider -ceq 'private-immutable') { return "$Module.$version" }
    return "$($policy.modules[$Module]).$version"
}

function Get-PackageHashMap([string[]]$Modules, [switch]$ValidateArchives) {
    $files = @(Get-ChildItem -LiteralPath $root -Force | Where-Object { $_.Extension -in '.nupkg', '.snupkg' })
    if ($files.Count -ne 2 * $releaseModules.Count) { throw 'Expected exactly one package and symbol pair per module' }
    $hashes = [ordered]@{}
    foreach ($module in $Modules) {
        $id = $policy.modules[$module]
        $key = Get-InventoryBase $module
        foreach ($extension in 'nupkg', 'snupkg') {
            $name = "$id.$version.$extension"
            $path = Join-Path $root $name
            if (!(Test-Path -LiteralPath $path -PathType Leaf) -or (realpath -e -q -- $path) -cne $path) {
                throw "Missing or linked release file $key.$extension"
            }
            $hashes["$key.$extension"] = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
        }
        if ($ValidateArchives) {
            try { Assert-PackagePair "$root/$id.$version.nupkg" "$root/$id.$version.snupkg" $id $version }
            catch { throw "Invalid package or symbols for $key" }
        }
    }
    return $hashes
}

function Get-NuGetPreflight([bool]$Recovery) {
    $hashes = Get-PackageHashMap $releaseModules -ValidateArchives
    $pending = @(Get-PendingPackageFile $hashes $Recovery)
    ConvertTo-Json -InputObject $hashes | Set-Content -LiteralPath "$env:RUNNER_TEMP/package-hashes.json"
    Write-Information "Verified $($hashes.Count - $pending.Count) existing files. Pending uploads: $($pending.Count)" -InformationAction Continue
    ConvertTo-Json -InputObject $pending -Compress
}

# Check the whole release before login and confirmation. Recheck the selected pair immediately before its push.
function Get-VerifiedPackageHashMap([string[]]$Modules = $releaseModules) {
    $inventory = Get-Content -Raw -LiteralPath "$env:GITHUB_WORKSPACE/artifacts/release-identity.json" | ConvertFrom-Json -AsHashtable
    if ($inventory.run -cne $env:GITHUB_RUN_ID -or $inventory.ref -cne $env:GITHUB_REF -or
        $inventory.commit -cne $env:GITHUB_SHA -or $inventory.files.Count -ne 2 * $releaseModules.Count) {
        throw 'Release inventory does not belong to this run, tag and commit'
    }
    $hashes = Get-PackageHashMap $Modules
    foreach ($name in $hashes.Keys) {
        if ($hashes[$name] -cne $inventory.files[$name]) { throw "Local package differs from inventory: $name" }
    }
    return $hashes
}

function Get-NuGetUploadPlan([string]$PendingJson) {
    $ordered = @(Get-UploadOrder (Get-VerifiedPackageHashMap) $PendingJson)
    $plan = [ordered]@{}
    foreach ($module in $releaseModules) {
        $id = Get-InventoryBase $module
        $pair = @($ordered | Where-Object { $_ -ceq "$id.nupkg" -or $_ -ceq "$id.snupkg" })
        if ($pair.Count) { $plan.Add($module, $pair) }
    }
    return $plan
}

function Publish-NuGetModule([string]$Module, [string]$PendingJson, [string]$ApiKey) {
    if ([string]::IsNullOrWhiteSpace($ApiKey)) { throw 'Missing NuGet publishing key' }
    if ($releaseModules -cnotcontains $Module) { throw 'Unknown release module' }
    $hashes = Get-VerifiedPackageHashMap $Module
    foreach ($name in (Get-UploadOrder $hashes $PendingJson)) {
        # Preflight absence can become stale during scans. Never replace a symbol or a package.
        if (!(Test-PackageMissing $name $hashes[$name])) {
            Write-Information "Verified $name became available since preflight. Skipping upload." -InformationAction Continue
            continue
        }
        Publish-RegistryFile $name $ApiKey
    }
}

function Publish-NuGetRelease([string]$PendingJson, [string]$ApiKey) {
    if ([string]::IsNullOrWhiteSpace($ApiKey)) { throw 'Missing NuGet publishing key' }
    $plan = Get-NuGetUploadPlan $PendingJson
    foreach ($module in $plan.Keys) {
        $pending = ConvertTo-Json -InputObject $plan[$module] -Compress
        Publish-NuGetModule $module $pending $ApiKey
    }
}
