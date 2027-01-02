$ErrorActionPreference = 'Stop'
if ($env:NUGET_PRIVATE_ROOT -or $env:NUGET_READ_TOKEN -or $env:NUGET_PRIVATE_PUBLISH_KEY -or $env:NUGET_API_KEY) {
    throw 'Run offline policy tests without registry credentials'
}
. "$PSScriptRoot/NuGetPolicy.ps1"

function Assert-Conflict([scriptblock]$Case, [string]$Reason) {
    try { & $Case }
    catch {
        if ($_.Exception.Message -notlike "*$Reason*") { throw }
        return
    }
    throw "Accepted invalid release: $Reason"
}

function Test-NuGetInventory {
    $workspace = [IO.Directory]::CreateTempSubdirectory()
    try {
        $actions = Join-Path $workspace.FullName '.github/actions'
        $null = [IO.Directory]::CreateDirectory("$actions/ci-settings")
        $null = [IO.Directory]::CreateDirectory("$actions/nuget-pack-all")
        $inventory = "$actions/ci-settings/repository.json"
        $release = "$actions/nuget-pack-all/release.json"
        $destination = '{"provider":"nuget.org","tagPrefix":"release/v"}'
        $settings = '{"packages":["Example.Core","Example.App"]}'
        Set-Content -LiteralPath $inventory -Value $settings
        Set-Content -LiteralPath $release -Value $destination
        $policy = Read-NuGetPolicy $workspace.FullName
        Assert-NuGetPolicy $policy ''
        if (($policy.modules.Keys -join ',') -cne 'slot1,slot2' -or
            ($policy.modules.Values -join ',') -cne 'Example.Core,Example.App') { throw 'Package order or identity changed' }

        $changed = $settings | ConvertFrom-Json
        [array]::Reverse($changed.packages)
        $changed | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $inventory
        $policy = Read-NuGetPolicy $workspace.FullName
        if ($policy.modules.slot1 -cne 'Example.App' -or $policy.modules.slot2 -cne 'Example.Core') {
            throw 'Inventory changes did not reach the release plan'
        }

        Set-Content -LiteralPath $release -Value '{"provider":"nuget.org","tagPrefix":"release/v","modules":{"Other":"Example.Other"}}'
        Assert-Conflict { Read-NuGetPolicy $workspace.FullName } 'Invalid NuGet inventory'
        Set-Content -LiteralPath $release -Value $destination
        foreach ($invalid in '{}', '{"packages":[]}', '{"packages":[{"id":"Example.App"}]}', $settings.Replace('Example.App', 'example.core')) {
            Set-Content -LiteralPath $inventory -Value $invalid
            Assert-Conflict { Read-NuGetPolicy $workspace.FullName } 'Invalid NuGet inventory'
        }

        @{ provider = 'private-immutable'; tagPrefix = 'release/v'; rootSha256 = 'a' * 64 } |
            ConvertTo-Json | Set-Content -LiteralPath $release
        Set-Content -LiteralPath $inventory -Value $settings
        $policy = Read-NuGetPolicy $workspace.FullName
        if ($policy.modules.slot1 -cne 'Example.Core' -or $policy.modules.slot2 -cne 'Example.App') {
            throw 'Private release slots do not match the package order'
        }
    } finally { $workspace.Delete($true) }
}

function Test-PrivateGateway {
    . "$PSScriptRoot/NuGetRegistry.ps1"
    function curl { throw 'Unexpected public registry access' }
    function dotnet { throw 'Unexpected public publisher' }
    function Invoke-RestMethod { throw 'Unexpected signing request' }
    function Start-Sleep { throw 'Unexpected retry of a private read' }

    $version = '1.2.3-preview001'
    $privateRoot = 'https://packages.example.test/release'
    $policy = @{
        provider = 'private-immutable'
        tagPrefix = 'release/v'
        rootSha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($privateRoot))).ToLowerInvariant()
        modules = [ordered]@{ slot1 = 'ExampleApp.Base' }
    }
    Assert-NuGetPolicy $policy $privateRoot
    Assert-NuGetCredentials $policy.provider $false $true $true
    foreach ($invalid in '', 'https://other.example.test/release', "$privateRoot/other", "${privateRoot}?query",
        'http://packages.example.test/release', 'https://user@packages.example.test/release', 'https://api.nuget.org') {
        Assert-Conflict { Assert-NuGetPolicy $policy $invalid } 'Unapproved'
    }
    Assert-Conflict { Assert-NuGetPolicy @{} '' } 'Missing'
    Assert-Conflict { Assert-NuGetCredentials $policy.provider $true $true $true } 'conflicting'
    Assert-Conflict { Assert-NuGetCredentials $policy.provider $false $false $true } 'Missing'
    Assert-Conflict { Assert-NuGetCredentials $policy.provider $false $true $false } 'Missing'
    $public = @{ provider = 'nuget.org'; tagPrefix = 'release/v'; modules = @{ Core = 'ExampleApp.Base' } }
    Assert-NuGetPolicy $public ''
    Assert-NuGetCredentials $public.provider $true $false $false
    Assert-Conflict { Assert-NuGetPolicy $public $privateRoot } 'Unexpected private'
    Assert-Conflict { Assert-NuGetCredentials $public.provider $true $true $false } 'conflicting'
    $public.provider = 'packages-only'
    Assert-Conflict { Assert-NuGetPolicy $public '' } 'Unsupported'
    $public.modules.Other = 'exampleapp.base'
    Assert-Conflict { Assert-NuGetPolicy $public '' } 'duplicate'

    $nugetReadToken = 'offline-read'
    $temporary = [IO.Directory]::CreateTempSubdirectory()
    $root = $temporary.FullName
    $uploads = [Collections.Generic.List[string]]::new()
    $states = @{ package = 200; symbolpackage = 404 }
    function Invoke-WebRequest {
        [CmdletBinding()]
        param([string]$Method, [string]$Uri, [hashtable]$Headers, [int]$MaximumRedirection = -1,
            [int]$ConnectionTimeoutSeconds, [int]$OperationTimeoutSeconds, [switch]$SkipHttpErrorCheck,
            [string]$OutFile, [switch]$PassThru, [hashtable]$Form)
        if ($MaximumRedirection -ne 0 -or !$SkipHttpErrorCheck -or !$ConnectionTimeoutSeconds -or !$OperationTimeoutSeconds) {
            throw 'Missing private request limits'
        }
        foreach ($resource in 'package', 'symbolpackage') {
            $endpoint = "$privateRoot/api/v2/$resource"
            $extension = if ($resource -eq 'package') { 'nupkg' } else { 'snupkg' }
            $file = Join-Path $root "ExampleApp.Base.$version.$extension"
            if ($Method -ceq 'GET' -and $Uri -ceq "$endpoint/exampleapp.base/$version") {
                if ($Headers.Authorization -cne 'Bearer offline-read' -or $Headers['X-NuGet-ApiKey'] -or !$PassThru -or
                    $OutFile -cne (Join-Path $root "slot1.$version.$extension")) { throw 'Invalid read' }
                if ($states[$resource] -eq 200) { [IO.File]::Copy($file, $OutFile, $true) }
                return @{ StatusCode = $states[$resource] }
            }
            if ($Method -ceq 'PUT' -and $Uri -ceq $endpoint) {
                if ($Headers['X-NuGet-ApiKey'] -cne 'offline-write' -or $Headers.Authorization -or
                    $Form.package.FullName -cne $file) { throw 'Invalid upload' }
                if ($submitStatus -eq 201) {
                    $uploads.Add($resource)
                    $states[$resource] = 200
                }
                return @{ StatusCode = $submitStatus }
            }
        }
        throw 'Unexpected private request'
    }
    try {
        $expected = [ordered]@{}
        foreach ($extension in 'nupkg', 'snupkg') {
            $file = Join-Path $root "ExampleApp.Base.$version.$extension"
            Set-Content -LiteralPath $file -Value $extension
            $expected["slot1.$version.$extension"] = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
        }
        $pending = @(Get-PendingPackages $expected $true)
        if ($pending.Count -ne 1 -or $pending[0] -cne "slot1.$version.snupkg") { throw 'Incorrect private recovery' }
        foreach ($submitStatus in 302, 307, 409, 500) {
            Assert-Conflict { Publish-RegistryFile $pending[0] 'offline-write' } 'submission failed'
        }
        $submitStatus = 201
        Publish-RegistryFile $pending[0] 'offline-write'
        Wait-PackagePublication $expected
        $states.package = 404
        Publish-RegistryFile "slot1.$version.nupkg" 'offline-write'
        if (($uploads -join ',') -cne 'symbolpackage,package') { throw 'Unexpected private publication sequence' }
        Assert-Conflict { Get-PublishedHash "slot2.$version.nupkg" } 'Invalid private'
        foreach ($readStatus in 301, 307, 403, 503) {
            $states.package = $readStatus
            Assert-Conflict { Get-PendingPackages $expected $true } 'readback failed'
        }
        $states.package = 200
        $expected["slot1.$version.snupkg"] = 'different'
        Assert-Conflict { Get-PendingPackages $expected $true } 'content differs'
    } finally { $temporary.Delete($true) }
}

Test-NuGetInventory
Test-PrivateGateway

# Run the actual decision logic without a network, publisher credentials or real sleeps.
$files = [ordered]@{ 'A.nupkg' = 'primary'; 'A.snupkg' = 'symbols' }
$registry = @{ 'A.nupkg' = 'absent'; 'A.snupkg' = 'absent' }
function Get-PublishedHash([string]$Name) { return $registry[$Name] }

if (((Get-PendingPackages $files $false) -join ',') -cne 'A.nupkg,A.snupkg') { throw 'Initial publication order' }
if (((Get-UploadOrder $files '["A.snupkg","A.nupkg"]') -join ',') -cne 'A.nupkg,A.snupkg') { throw 'Order changed' }
Assert-Conflict { Get-UploadOrder $files '["A.nupkg","A.nupkg"]' } 'repeated'
Assert-Conflict { Get-UploadOrder $files '["B.nupkg"]' } 'Unknown'
Assert-Conflict { Get-UploadOrder $files '"A.nupkg"' } 'Expected pending'
Assert-Conflict { Get-UploadOrder $files '[]' } 'Expected pending'
Assert-Conflict { Get-UploadOrder $files '[["A.nupkg"]]' } 'Unknown'

$registry['A.nupkg'] = 'primary'
if (((Get-PendingPackages $files $true) -join ',') -cne 'A.snupkg') { throw 'Missing symbol recovery' }
$registry['A.snupkg'] = 'symbols'
if (@(Get-PendingPackages $files $true).Count) { throw 'Identical files must be left intact' }
Assert-Conflict { Get-PendingPackages $files $false } 'original release inventory'
$registry['A.snupkg'] = 'different'
Assert-Conflict { Wait-PackagePublication $files } 'content differs'
$registry['A.snupkg'] = $null
Assert-Conflict { Get-PendingPackages $files $true } 'No registry result'
$registry['A.nupkg'] = 'different'
Assert-Conflict { Get-PendingPackages $files $true } 'content differs'

$registry['A.nupkg'] = 'primary'
$registry['A.snupkg'] = 'absent'
$afterWait = @{ 'A.snupkg' = 'symbols' }
function Start-Sleep([int]$Seconds) {
    if ($Seconds -le 0) { throw 'Missing indexing backoff' }
    if (!$afterWait.Count) { throw 'Wait interrupted' }
    foreach ($name in $afterWait.Keys) { $registry[$name] = $afterWait[$name] }
    $afterWait.Clear()
}
Wait-PackagePublication $files
if ($registry['A.snupkg'] -cne 'symbols') { throw 'Promotion allowed before symbols were available' }
Wait-PackagePublication $files

foreach ($result in 'different', 'absent') {
    $registry['A.nupkg'] = 'absent'
    $registry['A.snupkg'] = 'symbols'
    $afterWait = @{ 'A.nupkg' = 'primary'; 'A.snupkg' = $result }
    $reason = if ($result -eq 'absent') { 'disappeared' } else { 'content differs' }
    Assert-Conflict { Wait-PackagePublication $files } $reason
}
$registry['A.snupkg'] = 'absent'
Assert-Conflict { Wait-PackagePublication $files } 'Wait interrupted'
