$signers = @()
function Get-PublishedHash([string]$Name) {
    $primary = $name.EndsWith('.nupkg')
    $id = $name.Substring(0, $name.LastIndexOf(".$version.", [StringComparison]::Ordinal)).ToLowerInvariant()
    $url = if ($primary) {
        "https://api.nuget.org/v3-flatcontainer/$id/$version/$($name.ToLowerInvariant())"
    } else {
        "https://www.nuget.org/api/v2/symbolpackage/$id/$version"
    }
    $download = Join-Path $temporary.FullName $name
    $status = curl --disable --proto '=https' --location --silent --show-error --header 'Cache-Control: no-cache' `
        --max-time 30 --connect-timeout 10 --retry 2 --retry-max-time 30 --output $download --write-out '%{http_code}' $url
    if ($status -eq '404') { return 'absent' }
    if ($status -ne '200') { throw "Cannot establish publication for $name (HTTP $status)" }
    if ($primary) {
        if (!$signers.Count) {
            $certificates = Invoke-RestMethod 'https://api.nuget.org/v3-index/repository-signatures/5.0.0/index.json' -ConnectionTimeoutSeconds 10 -OperationTimeoutSeconds 30
            foreach ($certificate in $certificates.signingCertificates) {
                $fingerprint = $certificate.fingerprints.'2.16.840.1.101.3.4.2.1'
                if ($fingerprint -notmatch '^[a-f0-9]{64}$') { throw 'Malformed NuGet.org signing certificate fingerprint' }
                $script:signers += '--certificate-fingerprint', $fingerprint
            }
            if (!$signers.Count) { throw 'No NuGet.org signing certificates' }
        }
        dotnet nuget verify $download --all @signers | Out-Host
        # Only the downloaded copy is reconstructed. The original remains the attestation subject.
        zip -qd $download .signature.p7s | Out-Host
    }
    return (Get-FileHash -LiteralPath $download -Algorithm SHA256).Hash
}
