$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

# Exercise the release feed offline. Only registry I/O and signature verification are doubles.
if ($env:NUGET_API_KEY -or $env:NUGET_PRIVATE_ROOT -or $env:NUGET_READ_TOKEN -or $env:NUGET_PRIVATE_PUBLISH_KEY) {
    throw 'Run registry tests without publishing credentials'
}
. "$PSScriptRoot/NuGetPolicy.ps1"
$configuration = Read-NuGetPolicy
$first = @($configuration.modules.Keys)[0]
$version = $env:RELEASE_VERSION
$packageName = "$($configuration.modules[$first]).$version.nupkg"
$symbolName = [IO.Path]::ChangeExtension($packageName, '.snupkg')
$feed = Join-Path $env:RUNNER_TEMP 'release-feed'
$original = Join-Path $feed $packageName
$symbols = Join-Path $feed $symbolName
$originalHash = (Get-FileHash -LiteralPath $original -Algorithm SHA256).Hash
$symbolHash = (Get-FileHash -LiteralPath $symbols -Algorithm SHA256).Hash

function curl {
    if ($env:NUGET_API_KEY -or $policy.provider -cne 'nuget.org' -or $args -contains '--location') {
        throw 'Unapproved registry download'
    }
    $outputIndex = [Array]::IndexOf($args, '--output')
    if ($outputIndex -lt 0) { throw 'Missing download destination' }
    $destination = $args[$outputIndex + 1]
    $source = $downloads[$args[-1]]
    if (!$source -or $destination -cne (Join-Path $temporary.FullName ([IO.Path]::GetFileName($source)))) {
        throw 'Unexpected registry URL or download destination'
    }
    if ($registryStatus -eq 'timeout') { throw 'Registry timeout' }
    if ($source -ceq $symbols -and $symbolState -eq 'redirect' -and $args[-1] -cne $symbolCdn) {
        return "302 $symbolCdn"
    }
    if ($registryStatus -ne '200') { return $registryStatus }
    if ($source -ceq $symbols -and $symbolState -eq 'missing') { return '404' }
    [IO.File]::Copy($source, $destination, $true)
    if ($source -ceq $symbols -and $symbolState -eq 'changed') { Add-Content -LiteralPath $destination -Value 'changed' }
    return '200'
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

$saved = @{}
foreach ($name in 'GITHUB_WORKSPACE', 'RUNNER_TEMP', 'TMPDIR', 'PRIVATE_REPOSITORY') {
    $saved[$name] = [Environment]::GetEnvironmentVariable($name)
}
$sandbox = [IO.Directory]::CreateTempSubdirectory()
try {
    $workspace = $sandbox.FullName
    $env:GITHUB_WORKSPACE = $workspace
    $env:RUNNER_TEMP = $workspace
    $env:TMPDIR = $workspace
    $env:PRIVATE_REPOSITORY = [string]($configuration.provider -ceq 'private-immutable')
    if ($configuration.provider -ceq 'private-immutable') {
        $env:NUGET_PRIVATE_ROOT = 'https://packages.example.test'
        $configuration.rootSha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData(
            [Text.Encoding]::UTF8.GetBytes($env:NUGET_PRIVATE_ROOT))).ToLowerInvariant()
        $env:NUGET_PRIVATE_PUBLISH_KEY = 'offline-key'
        $env:NUGET_READ_TOKEN = 'offline-read'
    } else { $env:NUGET_API_KEY = 'offline-key' }
    $settings = [IO.Directory]::CreateDirectory("$workspace/.github/actions/ci-settings")
    Copy-Item -LiteralPath "$PSScriptRoot/../ci-settings/repository.json" -Destination $settings.FullName
    $directory = [IO.Directory]::CreateDirectory("$workspace/.github/actions/nuget-pack-all")
    $configuration.Remove('modules')
    $configuration | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $directory.FullName 'release.json')
    . "$PSScriptRoot/Reconcile-NuGet.ps1"
    function Wait-NuGetIndex { throw 'Unexpected retry of an offline read' }

    function Invoke-NuGetCertificateRequest([hashtable]$Options) {
        if ($Options.Uri -cne 'https://api.nuget.org/v3-index/repository-signatures/5.0.0/index.json' -or
            $Options.MaximumRedirection -ne 0 -or $Options.ConnectionTimeoutSeconds -ne 10 -or
            $Options.OperationTimeoutSeconds -ne 30) { throw 'Unexpected certificate request' }
        return @{ signingCertificates = $certificatesFixture }
    }

    function Invoke-NuGetGatewayRequest([hashtable]$Options) {
        if ($policy.provider -cne 'private-immutable' -or !$Options.Uri.StartsWith('https://packages.example.test/api/v2/') -or
            $Options.MaximumRedirection -ne 0 -or !$Options.SkipHttpErrorCheck -or
            $Options.ConnectionTimeoutSeconds -ne 10 -or $Options.OperationTimeoutSeconds -ne 30) {
            throw 'Unapproved private registry call'
        }
        if ($Options.Method -ceq 'PUT' -and $Options.Headers['X-NuGet-ApiKey'] -ceq 'offline-key' -and
            !$Options.PassThru -and !$Options.Headers.Authorization) {
            $calls.Uploads.Add($Options.Form.package.Name)
            return @{ StatusCode = 201 }
        }
        if ($Options.Method -cne 'GET' -or !$Options.PassThru -or $Options.Headers.Authorization -cne 'Bearer offline-read' -or
            $Options.Headers['X-NuGet-ApiKey']) { throw 'Invalid private operation' }
        $item = [IO.Path]::GetFileName($Options.OutFile)
        $file = "$($policy.modules[$item.Split('.')[0]]).$version$([IO.Path]::GetExtension($item))"
        if ($registryStatus -eq '404' -or ($file -ceq $symbolName -and $symbolState -eq 'missing')) {
            return @{ StatusCode = 404 }
        }
        [IO.File]::Copy((Join-Path $feed $file), $Options.OutFile, $true)
        if ($file -ceq $symbolName -and $symbolState -eq 'changed') { Add-Content -LiteralPath $Options.OutFile -Value 'changed' }
        return @{ StatusCode = 200 }
    }

    if ($env:NUGET_API_KEY -or $env:NUGET_PRIVATE_PUBLISH_KEY -or $env:NUGET_READ_TOKEN) {
        throw 'Key still available to child processes'
    }

    $calls = @{ Verifications = 0; Uploads = [Collections.Generic.List[string]]::new() }
    if ($policy.provider -ceq 'nuget.org') {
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
        $registryStatus = '302 https://unexpected.example.test/packages'
        Assert-RegistryFailure 'Unauthorized NuGet.org redirect'

        $symbolCdn = 'https://globalcdn.nuget.org/symbol-packages/exampleapp.core.1.2.3.snupkg'
        $downloads[$symbolCdn] = $symbols
        $symbolState = 'redirect'
        $registryStatus = "302 $symbolCdn"
        Assert-RegistryFailure 'Too many NuGet.org redirects' { Get-PublishedHash $symbolName }
        $registryStatus = '200'
        if ((Get-PublishedHash $symbolName) -cne $symbolHash) { throw 'Redirected symbol bytes changed' }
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
        $rejectSignature = $true
        Assert-RegistryFailure 'Signature rejected'
        if ((Get-FileHash -LiteralPath $packageDownload -Algorithm SHA256).Hash -cne $signedHash) {
            throw 'Rejected package was modified'
        }
        $rejectSignature = $false
        if ((Get-PublishedHash $packageName) -cne $originalHash -or $calls.Verifications -ne 2) {
            throw 'Expected verification and byte-for-byte reconstruction'
        }
    }

    # Start with every file missing from the registry.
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

    # Keep the full plan check before login. Only the publisher receives the write key.
    $steps = yq -o=json '.runs.steps' "$PSScriptRoot/../nuget-push-all/action.yml" | ConvertFrom-Json
    if (($steps.id -join ',') -cne 'plan,nuget-login,publish' -or $steps[1].if -cne "inputs.nuget-user != ''" -or
        !$steps[0].run.Contains('Get-NuGetUploadPlan $env:PENDING') -or
        !$steps[2].run.Contains('Publish-NuGetRelease $env:PENDING $nugetApiKey')) { throw 'Invalid upload sequence' }
    foreach ($step in $steps[0], $steps[2]) {
        if ($null -ne $step.if -or $step.env.RELEASE_VERSION -cne '${{ inputs.version }}' -or
            $step.env.PRIVATE_REPOSITORY -cne '${{ github.event.repository.private }}' -or
            $step.env.PENDING -cne '${{ inputs.pending }}' -or
            $step.env.NUGET_PRIVATE_ROOT -cne '${{ inputs.nuget-private-root }}') { throw 'Incorrect upload bindings' }
    }
    if ($steps[0].env.NUGET_API_KEY -or $steps[0].env.NUGET_PRIVATE_PUBLISH_KEY -or $steps[0].env.NUGET_READ_TOKEN -or
        $steps[2].env.NUGET_READ_TOKEN -cne '${{ inputs.nuget-read-token }}' -or
        $steps[2].env.NUGET_PRIVATE_PUBLISH_KEY -cne '${{ inputs.nuget-publish-key }}' -or
        $steps[2].env.NUGET_API_KEY -cne '${{ steps.nuget-login.outputs.NUGET_API_KEY }}') { throw 'Invalid credential scope' }

    # The pending array may arrive out of order. Only the declared inventory controls dispatch.
    $reversed = ConvertFrom-Json -InputObject $pending -NoEnumerate
    [array]::Reverse($reversed)
    $invalid = ConvertTo-Json -InputObject @($reversed[0], '../module') -Compress
    Assert-RegistryFailure 'Unknown or repeated' { Publish-NuGetRelease $invalid $nugetApiKey }
    if ($calls.Uploads.Count) { throw 'Invalid plan caused a partial write' }
    Publish-NuGetRelease (ConvertTo-Json -InputObject $reversed -Compress) $nugetApiKey
    $declared = Get-Content -Raw -LiteralPath "$PSScriptRoot/../ci-settings/repository.json" | ConvertFrom-Json
    $expectedUploads = foreach ($package in $declared.packages) {
        "$package.$version.nupkg"
        "$package.$version.snupkg"
    }
    if (($calls.Uploads -join ',') -cne ($expectedUploads -join ',')) { throw 'Unexpected fresh release upload sequence' }

    # Recover a single missing symbol using the same inventory.
    $calls.Uploads.Clear()
    $registryStatus = '200'
    $symbolState = 'missing'
    $pending = Get-NuGetPreflight -Recovery $true
    $symbolKey = "$(Get-InventoryBase $first).snupkg"
    if ($pending -cne "[`"$symbolKey`"]") { throw 'Expected a singleton pending JSON array' }

    # A mixed retry must keep the two modules separate and put the primary first.
    $last = Get-InventoryBase $releaseModules[-1]
    if ($releaseModules.Count -gt 1) {
        $second = $releaseModules[1]
        $other = Get-InventoryBase $second
        $retry = ConvertTo-Json -InputObject @("$other.snupkg", $symbolKey, "$other.nupkg") -Compress
        $registryStatus = '404'
        Publish-NuGetRelease $retry $nugetApiKey
        $secondName = "$($policy.modules[$second]).$version"
        if (($calls.Uploads -join ',') -cne "$symbolName,$secondName.nupkg,$secondName.snupkg") {
            throw 'Incorrect mixed retry sequence'
        }
        $calls.Uploads.Clear()
        $registryStatus = '200'
    }

    $plan = Get-NuGetUploadPlan $pending
    if ($plan.Count -ne 1 -or $plan[$first].Count -ne 1 -or $plan[$first][0] -cne $symbolKey) { throw 'Expected only the missing symbol' }
    Assert-RegistryFailure 'Missing NuGet publishing key' { Publish-NuGetRelease $pending }
    Publish-NuGetRelease $pending $nugetApiKey
    if ($calls.Uploads.Count -ne 1 -or $calls.Uploads[0] -cne $symbolName) { throw 'Expected only the missing symbol upload' }

    $symbolState = 'published'
    Publish-NuGetRelease $pending $nugetApiKey
    Wait-PackagePublication (Get-VerifiedPackageHashMap)
    $symbolState = 'changed'
    Assert-RegistryFailure 'content differs' { Publish-NuGetRelease $pending $nugetApiKey }
    Assert-RegistryFailure 'content differs' { Wait-PackagePublication (Get-VerifiedPackageHashMap) }
    $symbolState = 'published'
    $inventory.commit = 'other'
    $inventory | ConvertTo-Json | Set-Content -LiteralPath $manifest
    Assert-RegistryFailure 'does not belong' { Publish-NuGetRelease $pending $nugetApiKey }
    $inventory.commit = $env:GITHUB_SHA

    # Even a module with no pending files must match before login.
    $inventory.files["$last.nupkg"] = 'different'
    $inventory | ConvertTo-Json | Set-Content -LiteralPath $manifest
    Assert-RegistryFailure "Local package differs from inventory: $last.nupkg" { Get-NuGetUploadPlan $pending }
    Assert-RegistryFailure "Local package differs from inventory: $last.nupkg" { Publish-NuGetRelease $pending $nugetApiKey }
    $inventory.files[$symbolKey] = 'different'
    $inventory | ConvertTo-Json | Set-Content -LiteralPath $manifest
    Assert-RegistryFailure 'Local package differs' { Publish-NuGetRelease $pending $nugetApiKey }
    if ($calls.Uploads.Count -ne 1) { throw 'A matching or conflicting file was overwritten' }
    if ((Get-FileHash -LiteralPath $original -Algorithm SHA256).Hash -cne $originalHash) {
        throw 'Original release package changed'
    }
} finally {
    $env:NUGET_API_KEY = $null
    $env:NUGET_PRIVATE_ROOT = $null
    $env:NUGET_READ_TOKEN = $null
    $env:NUGET_PRIVATE_PUBLISH_KEY = $null
    foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
    $sandbox.Delete($true)
}
