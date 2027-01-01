$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
# Local validation and registry tools must never inherit the publishing key.
$nugetApiKey = $env:NUGET_API_KEY
$env:NUGET_API_KEY = $null
. "$PSScriptRoot/NuGetPolicy.ps1"
. "$PSScriptRoot/NuGetArchive.ps1"
. "$PSScriptRoot/NuGetRegistry.ps1"

$version = $env:RELEASE_VERSION
if ($version -cnotmatch '^[0-9]+\.[0-9]+\.[0-9]+(-preview[0-9]{3})?$' -or
    $env:GITHUB_REF -cne "refs/tags/release/v$version") {
    throw 'Package version does not match the release tag'
}

$root = Join-Path $env:GITHUB_WORKSPACE 'artifacts/packages'
$releaseModules = 'SharedKernel', 'Utils', 'EntityFramework', 'Hosting', 'Testing'
$temporary = [IO.Directory]::CreateTempSubdirectory()

function Get-PackageHashes([string[]]$Modules, [switch]$ValidateArchives) {
    $files = @(Get-ChildItem -LiteralPath $root -Force | Where-Object { $_.Extension -in '.nupkg', '.snupkg' })
    if ($files.Count -ne 2 * $releaseModules.Count) { throw 'Expected exactly five package and symbol pairs' }
    $hashes = [ordered]@{}
    foreach ($module in $Modules) {
        $id = "DRN.Framework.$module"
        foreach ($extension in 'nupkg', 'snupkg') {
            $name = "$id.$version.$extension"
            $path = Join-Path $root $name
            if (!(Test-Path -LiteralPath $path -PathType Leaf) -or (realpath -e -- $path) -cne $path) {
                throw "Missing or linked release file $name"
            }
            $hashes[$name] = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
        }
        if ($ValidateArchives) {
            Assert-PackagePair "$root/$id.$version.nupkg" "$root/$id.$version.snupkg" $id $version
        }
    }
    return $hashes
}

function Get-NuGetPreflight([bool]$Recovery) {
    $hashes = Get-PackageHashes $releaseModules -ValidateArchives
    $pending = @(Get-PendingPackages $hashes $Recovery)
    ConvertTo-Json -InputObject $hashes | Set-Content -LiteralPath "$env:RUNNER_TEMP/package-hashes.json"
    Write-Host "Verified $($hashes.Count - $pending.Count) existing files. Pending uploads: $($pending.Count)"
    ConvertTo-Json -InputObject $pending -Compress
}

# Check the whole release before login and confirmation. Recheck the selected pair immediately before its push.
function Get-VerifiedPackageHashes([string[]]$Modules = $releaseModules) {
    $inventory = Get-Content -Raw -LiteralPath "$env:GITHUB_WORKSPACE/artifacts/release-identity.json" | ConvertFrom-Json -AsHashtable
    if ($inventory.run -cne $env:GITHUB_RUN_ID -or $inventory.ref -cne $env:GITHUB_REF -or
        $inventory.commit -cne $env:GITHUB_SHA -or $inventory.files.Count -ne 2 * $releaseModules.Count) {
        throw 'Release inventory does not belong to this run, tag and commit'
    }
    $hashes = Get-PackageHashes $Modules
    foreach ($name in $hashes.Keys) {
        if ($hashes[$name] -cne $inventory.files[$name]) { throw "Local package differs from inventory: $name" }
    }
    return $hashes
}

function Get-NuGetUploadPlan([string]$PendingJson) {
    $ordered = @(Get-UploadOrder (Get-VerifiedPackageHashes) $PendingJson)
    foreach ($module in $releaseModules) {
        $id = "DRN.Framework.$module.$version"
        $pair = @($ordered | Where-Object { $_ -ceq "$id.nupkg" -or $_ -ceq "$id.snupkg" })
        if ($pair.Count) {
            "$module=$(ConvertTo-Json -InputObject $pair -Compress)"
        }
    }
}

function Publish-NuGetModule([string]$Module, [string]$PendingJson, [string]$ApiKey) {
    if (!$ApiKey) { throw 'Missing NuGet publishing key' }
    if ($releaseModules -cnotcontains $Module) { throw 'Unknown release module' }
    $hashes = Get-VerifiedPackageHashes $Module
    foreach ($name in (Get-UploadOrder $hashes $PendingJson)) {
        $options = @()
        if ($name.EndsWith('.nupkg')) {
            $options = @('--no-symbols')
        } elseif (!(Test-PackageMissing $name $hashes[$name])) {
            # NuGet.org allows symbol replacement. Preflight absence can become stale during scans.
            Write-Host "Verified $name became available since preflight. Skipping upload."
            continue
        }
        dotnet nuget push "$root/$name" @options --api-key $ApiKey --source https://api.nuget.org/v3/index.json
    }
}
