param([Parameter(Mandatory)][ValidateSet('Preflight', 'Push', 'Confirm')][string]$Mode)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
# Registry reads and local checks must not pass the short-lived key to child processes.
$apiKey = $env:NUGET_API_KEY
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
$modules = 'SharedKernel', 'Utils', 'EntityFramework', 'Hosting', 'Testing'
$files = @(Get-ChildItem -LiteralPath $root -Force | Where-Object { $_.Extension -in '.nupkg', '.snupkg' })
if ($files.Count -ne 2 * $modules.Count) { throw 'Expected exactly five package and symbol pairs' }
$hashes = [ordered]@{}
foreach ($module in $modules) {
    $id = "DRN.Framework.$module"
    foreach ($extension in 'nupkg', 'snupkg') {
        $name = "$id.$version.$extension"
        $path = Join-Path $root $name
        if (!(Test-Path -LiteralPath $path -PathType Leaf) -or (realpath -e -- $path) -cne $path) {
            throw "Missing or linked release file $name"
        }
        $hashes[$name] = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
    }
    if ($Mode -eq 'Preflight') {
        Assert-PackagePair "$root/$id.$version.nupkg" "$root/$id.$version.snupkg" $id $version
    }
}

$temporary = [IO.Directory]::CreateTempSubdirectory()

if ($Mode -eq 'Preflight') {
    $pending = @(Get-PendingPackages $hashes ($env:RECOVERY -eq 'true'))
    ConvertTo-Json -InputObject $hashes | Set-Content -LiteralPath "$env:RUNNER_TEMP/package-hashes.json"
    Write-Host "Verified $($hashes.Count - $pending.Count) existing files. Pending uploads: $($pending.Count)"
    "pending=$(ConvertTo-Json -InputObject $pending -Compress)" >> $env:GITHUB_OUTPUT
    return
}

$inventory = Get-Content -Raw -LiteralPath "$env:GITHUB_WORKSPACE/artifacts/release-identity.json" | ConvertFrom-Json -AsHashtable
if ($inventory.run -cne $env:GITHUB_RUN_ID -or $inventory.ref -cne $env:GITHUB_REF -or
    $inventory.commit -cne $env:GITHUB_SHA -or $inventory.files.Count -ne $hashes.Count) {
    throw 'Release inventory does not belong to this run, tag and commit'
}
foreach ($name in $hashes.Keys) {
    if ($hashes[$name] -cne $inventory.files[$name]) { throw "Local package differs from inventory: $name" }
}
if ($Mode -eq 'Confirm') {
    Wait-PackagePublication $hashes
    return
}

if (!$apiKey) { throw 'Missing NuGet publishing key' }
$pending = ConvertFrom-Json -InputObject $env:PENDING -NoEnumerate
foreach ($name in (Get-UploadOrder $hashes $pending)) {
    $options = @()
    if ($name.EndsWith('.nupkg')) {
        $options = @('--no-symbols')
    } elseif (!(Test-PackageMissing $name $hashes[$name])) {
        # NuGet.org allows symbol replacement. Preflight absence can become stale during scans.
        Write-Host "Verified $name became available since preflight. Skipping upload."
        continue
    }
    dotnet nuget push "$root/$name" @options --api-key $apiKey --source https://api.nuget.org/v3/index.json
}
