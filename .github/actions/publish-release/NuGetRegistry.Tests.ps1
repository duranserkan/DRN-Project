$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

# Exercise the release feed offline. Only registry I/O and signature verification are doubles.
if ($env:NUGET_API_KEY) { throw 'Run registry tests without publishing credentials' }
$version = $env:RELEASE_VERSION
$packageName = "DRN.Framework.SharedKernel.$version.nupkg"
$symbolName = "DRN.Framework.SharedKernel.$version.snupkg"
$feed = Join-Path $env:RUNNER_TEMP 'release-feed'
$original = Join-Path $feed $packageName
$symbols = Join-Path $feed $symbolName
$originalHash = (Get-FileHash -LiteralPath $original -Algorithm SHA256).Hash
$symbolHash = (Get-FileHash -LiteralPath $symbols -Algorithm SHA256).Hash

function curl {
    if ($env:NUGET_API_KEY) { throw 'Publishing key reached the downloader' }
    $outputIndex = [Array]::IndexOf($args, '--output')
    if ($outputIndex -lt 0) { throw 'Missing download destination' }
    $destination = $args[$outputIndex + 1]
    $source = $downloads[$args[-1]]
    if (!$source -or $destination -cne (Join-Path $temporary.FullName ([IO.Path]::GetFileName($source)))) {
        throw 'Unexpected registry URL or download destination'
    }
    if ($registryStatus -eq 'timeout') { throw 'Registry timeout' }
    if ($registryStatus -ne '200') { return $registryStatus }
    if ($source -ceq $symbols -and $symbolState -eq 'missing') { return '404' }
    [IO.File]::Copy($source, $destination, $true)
    if ($source -ceq $symbols -and $symbolState -eq 'changed') { Add-Content -LiteralPath $destination -Value 'changed' }
    return '200'
}

function Invoke-RestMethod([string]$Uri) {
    if ($Uri -cne 'https://api.nuget.org/v3-index/repository-signatures/5.0.0/index.json') {
        throw 'Unexpected certificate endpoint'
    }
    return @{ signingCertificates = $certificatesFixture }
}

function dotnet {
    if ($env:NUGET_API_KEY -or $args[0] -cne 'nuget') { throw 'Unexpected command or key exposure' }
    $file = [IO.Path]::GetFileName($args[2])
    if ($args[1] -ceq 'push') {
        if ($args[2] -cne "$workspace/artifacts/packages/$file" -or $args -cnotcontains '--api-key' -or
            $args -cnotcontains 'offline-key' -or $args -cnotcontains '--source' -or
            $args -cnotcontains 'https://api.nuget.org/v3/index.json' -or $args -ccontains '--skip-duplicate') {
            throw 'Unexpected package submission'
        }
        $primary = [IO.Path]::GetExtension($file) -ceq '.nupkg'
        if (($args -ccontains '--no-symbols') -ne $primary) { throw "Incorrect --no-symbols for $file" }
        $calls.Uploads.Add($file)
        return
    }
    if ($args[1] -cne 'verify' -or $args -cnotcontains '--all' -or @($args -ceq '--certificate-fingerprint').Count -ne 2) {
        throw 'Expected verification restricted to both repository signers'
    }
    foreach ($fingerprint in $firstSigner, $secondSigner) {
        $index = [Array]::IndexOf($args, $fingerprint)
        if ($index -lt 1 -or $args[$index - 1] -cne '--certificate-fingerprint') { throw 'Missing repository signer' }
    }
    if ($args[2] -cne (Join-Path $temporary.FullName $file) -or
        (Get-FileHash -LiteralPath $args[2] -Algorithm SHA256).Hash -cne $signedHashes[$file]) {
        throw 'Package changed before verification'
    }
    $calls.Verifications++
    if ($rejectSignature) { throw 'Signature rejected' }
}

function Assert-RegistryFailure([string]$Reason, [scriptblock]$Case = { Get-PublishedHash $packageName }) {
    try { $null = & $Case }
    catch {
        if (!$_.Exception.Message.Contains($Reason)) { throw }
        return
    }
    throw "Accepted invalid registry result: $Reason"
}

function Start-Sleep { throw 'Unexpected retry of an offline read' }

$saved = @{}
foreach ($name in 'GITHUB_WORKSPACE', 'RUNNER_TEMP', 'TMPDIR') {
    $saved[$name] = [Environment]::GetEnvironmentVariable($name)
}
$sandbox = [IO.Directory]::CreateTempSubdirectory()
try {
    $workspace = $sandbox.FullName
    $env:GITHUB_WORKSPACE = $workspace
    $env:RUNNER_TEMP = $workspace
    $env:TMPDIR = $workspace
    $env:NUGET_API_KEY = 'offline-key'
    . "$PSScriptRoot/Reconcile-NuGet.ps1"
    if ($env:NUGET_API_KEY) { throw 'Publishing key still available to child processes' }

    $packageDownload = Join-Path $temporary.FullName $packageName
    $downloads = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    $signedHashes = @{}
    $signature = Join-Path $workspace '.signature.p7s'
    Set-Content -LiteralPath $signature -Value 'Offline signature fixture'
    foreach ($package in Get-ChildItem -LiteralPath $feed -File -Filter '*.nupkg') {
        $id = $package.BaseName.Substring(0, $package.BaseName.Length - $version.Length - 1).ToLowerInvariant()
        $fixture = Join-Path $workspace $package.Name
        [IO.File]::Copy($package.FullName, $fixture)
        zip -qj $fixture $signature
        $signedHashes[$package.Name] = (Get-FileHash -LiteralPath $fixture -Algorithm SHA256).Hash
        $downloads["https://api.nuget.org/v3-flatcontainer/$id/$version/$id.$version.nupkg"] = $fixture
        $downloads["https://www.nuget.org/api/v2/symbolpackage/$id/$version"] = [IO.Path]::ChangeExtension($package.FullName, '.snupkg')
    }
    $signedHash = $signedHashes[$packageName]
    if ($signedHash -ceq $originalHash) { throw 'Missing fixture signature' }

    $registryStatus = '404'
    if ((Get-PublishedHash $packageName) -cne 'absent') { throw 'Expected a missing package' }
    foreach ($registryStatus in '403', '429', '503') { Assert-RegistryFailure "HTTP $registryStatus" }
    $registryStatus = 'timeout'
    Assert-RegistryFailure 'Registry timeout'

    $registryStatus = '200'
    $symbolState = 'published'
    $certificatesFixture = @()
    if ((Get-PublishedHash $symbolName) -cne $symbolHash) { throw 'Symbol bytes changed' }
    Assert-RegistryFailure 'No NuGet.org signing certificates'
    $certificatesFixture = @(@{ fingerprints = @{ '2.16.840.1.101.3.4.2.1' = 'invalid' } })
    Assert-RegistryFailure 'Malformed NuGet.org signing certificate fingerprint'

    $firstSigner = 'A' * 64
    $secondSigner = 'B' * 64
    $certificatesFixture = @(
        @{ fingerprints = @{ '2.16.840.1.101.3.4.2.1' = $firstSigner } }
        @{ fingerprints = @{ '2.16.840.1.101.3.4.2.1' = $secondSigner } }
    )
    $calls = @{ Verifications = 0; Uploads = [Collections.Generic.List[string]]::new() }
    $rejectSignature = $true
    Assert-RegistryFailure 'Signature rejected'
    if ((Get-FileHash -LiteralPath $packageDownload -Algorithm SHA256).Hash -cne $signedHash) {
        throw 'Rejected package was modified'
    }
    $rejectSignature = $false
    if ((Get-PublishedHash $packageName) -cne $originalHash -or $calls.Verifications -ne 2) {
        throw 'Expected verification and byte-for-byte reconstruction'
    }

    # Start with all ten files missing from the registry.
    $null = [IO.Directory]::CreateDirectory("$workspace/artifacts")
    Copy-Item -LiteralPath $feed -Destination "$workspace/artifacts/packages" -Recurse
    $registryStatus = '404'
    $pending = Get-NuGetPreflight -Recovery $false
    $inventory = @{
        run = $env:GITHUB_RUN_ID
        ref = $env:GITHUB_REF
        commit = $env:GITHUB_SHA
        files = Get-Content -LiteralPath "$workspace/package-hashes.json" -Raw | ConvertFrom-Json -AsHashtable
    }
    $manifest = "$workspace/artifacts/release-identity.json"
    $inventory | ConvertTo-Json | Set-Content -LiteralPath $manifest

    # Dispatch the real plan in the order declared by the composite action.
    $pendingByModule = @{}
    foreach ($entry in Get-NuGetUploadPlan $pending) {
        $module, $pair = $entry -split '=', 2
        $pendingByModule.Add($module, $pair)
    }
    $steps = yq -o=json '.runs.steps' "$PSScriptRoot/../nuget-push-all/action.yml" | ConvertFrom-Json
    foreach ($step in $steps) {
        if ($step.uses -cne '$/.github/actions/nuget-push') { continue }
        $module = $step.with.module
        $guard = "steps.plan.outputs.$module"
        if ($step.if -cne $guard -or $step.with.pending -cne ('${{ ' + $guard + ' }}') -or
            $step.with.version -cne '${{ inputs.version }}' -or
            $step.with.'nuget-api-key' -cne '${{ steps.nuget-login.outputs.NUGET_API_KEY }}') {
            throw "Incorrect upload bindings for $module"
        }
        Publish-NuGetModule $module $pendingByModule[$module] $nugetApiKey
    }
    $expectedUploads = foreach ($module in 'SharedKernel', 'Utils', 'EntityFramework', 'Hosting', 'Testing') {
        "DRN.Framework.$module.$version.nupkg"
        "DRN.Framework.$module.$version.snupkg"
    }
    if (($calls.Uploads -join ',') -cne ($expectedUploads -join ',')) { throw 'Unexpected fresh release upload sequence' }

    # Recover a single missing symbol using the same inventory.
    $calls.Uploads.Clear()
    $registryStatus = '200'
    $symbolState = 'missing'
    $pending = Get-NuGetPreflight -Recovery $true
    if ($pending -cne "[`"$symbolName`"]") { throw 'Expected a singleton pending JSON array' }

    # A mixed retry must keep the two modules separate and put the primary first.
    $utils = "DRN.Framework.Utils.$version"
    $retry = ConvertTo-Json -InputObject @("$utils.snupkg", $symbolName, "$utils.nupkg") -Compress
    $mixed = @(Get-NuGetUploadPlan $retry)
    if ($mixed.Count -ne 2 -or $mixed[0] -cne "SharedKernel=$pending" -or
        $mixed[1] -cne "Utils=[`"$utils.nupkg`",`"$utils.snupkg`"]") { throw 'Incorrect per-module upload plan' }

    $plan = @(Get-NuGetUploadPlan $pending)
    if ($plan.Count -ne 1 -or $plan[0] -cne "SharedKernel=$pending") { throw 'Expected only the missing SharedKernel symbol' }
    Assert-RegistryFailure 'Missing NuGet publishing key' { Publish-NuGetModule SharedKernel $pending }
    Assert-RegistryFailure 'Unknown release module' { Publish-NuGetModule '../SharedKernel' $pending $nugetApiKey }
    Assert-RegistryFailure 'Unknown or repeated' { Publish-NuGetModule Utils $pending $nugetApiKey }
    Publish-NuGetModule SharedKernel $pending $nugetApiKey
    if ($calls.Uploads.Count -ne 1 -or $calls.Uploads[0] -cne $symbolName) { throw 'Expected only the missing symbol upload' }

    $symbolState = 'published'
    Publish-NuGetModule SharedKernel $pending $nugetApiKey
    Wait-PackagePublication (Get-VerifiedPackageHashes)
    $symbolState = 'changed'
    Assert-RegistryFailure 'content differs' { Publish-NuGetModule SharedKernel $pending $nugetApiKey }
    Assert-RegistryFailure 'content differs' { Wait-PackagePublication (Get-VerifiedPackageHashes) }
    $symbolState = 'published'
    $inventory.commit = 'other'
    $inventory | ConvertTo-Json | Set-Content -LiteralPath $manifest
    Assert-RegistryFailure 'does not belong' { Publish-NuGetModule SharedKernel $pending $nugetApiKey }
    $inventory.commit = $env:GITHUB_SHA

    # Even a module with no pending files must match before login.
    $inventory.files["$utils.nupkg"] = 'different'
    $inventory | ConvertTo-Json | Set-Content -LiteralPath $manifest
    Assert-RegistryFailure "Local package differs from inventory: $utils.nupkg" { Get-NuGetUploadPlan $pending }
    $inventory.files[$symbolName] = 'different'
    $inventory | ConvertTo-Json | Set-Content -LiteralPath $manifest
    Assert-RegistryFailure 'Local package differs' { Publish-NuGetModule SharedKernel $pending $nugetApiKey }
    if ($calls.Uploads.Count -ne 1) { throw 'A matching or conflicting file was overwritten' }
    if ((Get-FileHash -LiteralPath $original -Algorithm SHA256).Hash -cne $originalHash) {
        throw 'Original release package changed'
    }
} finally {
    $env:NUGET_API_KEY = $null
    foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
    $sandbox.Delete($true)
}
