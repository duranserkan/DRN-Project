$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
. "$PSScriptRoot/NuGetRegistry.ps1"

# Only transport and the signature verifier are doubles. Use real package bytes, zip and SHA-256.
$version = $env:RELEASE_VERSION
$packageName = "DRN.Framework.SharedKernel.$version.nupkg"
$symbolName = "DRN.Framework.SharedKernel.$version.snupkg"
$feed = Join-Path $env:RUNNER_TEMP 'release-feed'
$original = Join-Path $feed $packageName
$symbols = Join-Path $feed $symbolName
$originalHash = (Get-FileHash -LiteralPath $original -Algorithm SHA256).Hash
$symbolHash = (Get-FileHash -LiteralPath $symbols -Algorithm SHA256).Hash

function curl {
    $outputIndex = [Array]::IndexOf($args, '--output')
    if ($outputIndex -lt 0) { throw 'Missing download destination' }
    $destination = $args[$outputIndex + 1]
    if ($args[-1] -ceq "https://api.nuget.org/v3-flatcontainer/drn.framework.sharedkernel/$version/$($packageName.ToLowerInvariant())") {
        if ($destination -cne $packageDownload) { throw 'Unexpected package destination' }
        $source = $signedFixture
    } elseif ($args[-1] -ceq "https://www.nuget.org/api/v2/symbolpackage/drn.framework.sharedkernel/$version") {
        if ($destination -cne $symbolDownload) { throw 'Unexpected symbol destination' }
        $source = $symbols
    } else { throw 'Unexpected registry URL' }
    if ($registryStatus -eq 'timeout') { throw 'Registry timeout' }
    if ($registryStatus -eq '200') { [IO.File]::Copy($source, $destination, $true) }
    return $registryStatus
}

function Invoke-RestMethod([string]$Uri) {
    if ($Uri -cne 'https://api.nuget.org/v3-index/repository-signatures/5.0.0/index.json') {
        throw 'Unexpected certificate endpoint'
    }
    return @{ signingCertificates = $certificatesFixture }
}

function dotnet {
    $expected = "nuget verify $packageDownload --all --certificate-fingerprint $firstSigner --certificate-fingerprint $secondSigner"
    if (($args -join ' ') -cne $expected) { throw 'Expected both repository signers and the downloaded package' }
    if ((Get-FileHash -LiteralPath $packageDownload -Algorithm SHA256).Hash -cne $signedHash) {
        throw 'Package changed before verification'
    }
    $script:verifications++
    if ($rejectSignature) { throw 'Signature rejected' }
}

function Assert-RegistryFailure([string]$Reason) {
    try { $null = Get-PublishedHash $packageName }
    catch {
        if (!$_.Exception.Message.Contains($Reason)) { throw }
        return
    }
    throw "Accepted invalid registry result: $Reason"
}

$temporary = [IO.Directory]::CreateTempSubdirectory()
try {
    $packageDownload = Join-Path $temporary.FullName $packageName
    $symbolDownload = Join-Path $temporary.FullName $symbolName
    $signedFixture = Join-Path $temporary.FullName 'registry.nupkg'
    [IO.File]::Copy($original, $signedFixture)
    Push-Location -LiteralPath $temporary.FullName
    try {
        Set-Content -LiteralPath '.signature.p7s' -Value 'Offline signature fixture'
        zip -q $signedFixture .signature.p7s
    } finally { Pop-Location }
    $signedHash = (Get-FileHash -LiteralPath $signedFixture -Algorithm SHA256).Hash
    if ($signedHash -ceq $originalHash) { throw 'Missing fixture signature' }

    $registryStatus = '404'
    if ((Get-PublishedHash $packageName) -cne 'absent') { throw 'Expected a missing package' }
    foreach ($registryStatus in '403', '429', '503') { Assert-RegistryFailure "HTTP $registryStatus" }
    $registryStatus = 'timeout'
    Assert-RegistryFailure 'Registry timeout'

    $registryStatus = '200'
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
    $verifications = 0
    $rejectSignature = $true
    Assert-RegistryFailure 'Signature rejected'
    if ((Get-FileHash -LiteralPath $packageDownload -Algorithm SHA256).Hash -cne $signedHash) {
        throw 'Rejected package was modified'
    }
    $rejectSignature = $false
    if ((Get-PublishedHash $packageName) -cne $originalHash -or $verifications -ne 2) {
        throw 'Expected verification and byte-for-byte reconstruction'
    }
    if ((Get-FileHash -LiteralPath $original -Algorithm SHA256).Hash -cne $originalHash) {
        throw 'Original release package changed'
    }
} finally { $temporary.Delete($true) }
