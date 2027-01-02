$signers = @()
$temporary = [IO.Directory]::CreateTempSubdirectory()

# Offline fixtures replace only the transport, after the request has been assembled.
function Invoke-NuGetCertificateRequest([hashtable]$Options) {
    Invoke-RestMethod @Options
}

function Invoke-NuGetGatewayRequest([hashtable]$Options) {
    Invoke-WebRequest @Options
}

function Read-NuGetOrgFile([string]$Url, [string]$Download) {
    # Symbol downloads can move to the public CDN. Inspect the redirect before following it.
    for ($hop = 0; $hop -lt 2; $hop++) {
        $result = curl --disable --proto '=https' --globoff --silent --header 'Cache-Control: no-cache' `
            --max-time 30 --connect-timeout 10 --retry 2 --retry-max-time 30 --output $Download `
            --write-out '%{http_code} %{redirect_url}' $Url
        $status, $next = $result -split ' ', 2
        if ($status -notin '301', '302', '303', '307', '308') { return $status }
        if ($next -cnotmatch '\Ahttps://globalcdn\.nuget\.org/[A-Za-z0-9._/+%-]+(?:\?[^\s#]*)?\z') {
            throw 'Unauthorized NuGet.org redirect'
        }
        $Url = $next
    }
    throw 'Too many NuGet.org redirects'
}

function Get-NuGetOrgHash([string]$Name) {
    $primary = $name.EndsWith('.nupkg')
    $id = $name.Substring(0, $name.LastIndexOf(".$version.", [StringComparison]::Ordinal)).ToLowerInvariant()
    $url = if ($primary) {
        "https://api.nuget.org/v3-flatcontainer/$id/$version/$($name.ToLowerInvariant())"
    } else {
        "https://www.nuget.org/api/v2/symbolpackage/$id/$version"
    }
    $download = Join-Path $temporary.FullName $name
    $status = Read-NuGetOrgFile $url $download
    if ($status -eq '404') { return 'absent' }
    if ($status -ne '200') { throw "Cannot establish publication for $name (HTTP $status)" }
    if ($primary) {
        if (!$signers.Count) {
            $certificates = Invoke-NuGetCertificateRequest @{
                Uri = 'https://api.nuget.org/v3-index/repository-signatures/5.0.0/index.json'
                MaximumRedirection = 0
                ConnectionTimeoutSeconds = 10
                OperationTimeoutSeconds = 30
            }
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

# A private gateway must return the original bytes for both roles and prohibit replacement.
# The signed inventory contains only a slot, version and extension. Expand the ID only at the gateway.
function Invoke-PrivateRegistry([string]$Name, [string]$Method, [string]$ApiKey) {
    $slot = $Name.Split('.')[0]
    $extension = [IO.Path]::GetExtension($Name)
    if ($policy.provider -cne 'private-immutable' -or $policy.modules.Keys -cnotcontains $slot -or
        $extension -cnotin '.nupkg', '.snupkg' -or $Name -cne "$slot.$version$extension") {
        throw 'Invalid private NuGet file'
    }
    $id = $policy.modules[$slot]
    $file = "$id.$version$extension"
    $resource = if ($extension -ceq '.nupkg') { 'package' } else { 'symbolpackage' }
    $options = @{
        Method = $Method
        MaximumRedirection = 0
        SkipHttpErrorCheck = $true
        ConnectionTimeoutSeconds = 10
        OperationTimeoutSeconds = 30
        ErrorAction = 'Stop'
    }
    if ($Method -ceq 'GET') {
        if ($nugetReadToken -cnotmatch '\A[A-Za-z0-9._~+/=-]+\z') { throw 'Missing or invalid private read token' }
        $options.Uri = "$privateRoot/api/v2/$resource/$($id.ToLowerInvariant())/$version"
        $options.Headers = @{ Authorization = "Bearer $nugetReadToken"; 'Cache-Control' = 'no-cache' }
        $options.OutFile = Join-Path $temporary.FullName $Name
        $options.PassThru = $true
    } elseif ($Method -ceq 'PUT') {
        if ($ApiKey -cnotmatch '\A[A-Za-z0-9._~+/=-]+\z') { throw 'Missing or invalid private publishing key' }
        $options.Uri = "$privateRoot/api/v2/$resource"
        $options.Headers = @{ 'X-NuGet-ApiKey' = $ApiKey }
        $options.Form = @{ package = Get-Item -LiteralPath (Join-Path $root $file) }
    } else { throw 'Unsupported private NuGet operation' }
    try { $status = (Invoke-NuGetGatewayRequest $options).StatusCode }
    catch { throw 'Private NuGet request failed' }
    if ($Method -ceq 'GET') {
        if ($status -eq 404) { return 'absent' }
        if ($status -ne 200) { throw 'Private NuGet readback failed' }
        return (Get-FileHash -LiteralPath $options.OutFile -Algorithm SHA256).Hash
    }
    if ($status -notin 201, 202) { throw 'Private NuGet submission failed' }
}

function Get-PublishedHash([string]$Name) {
    if ($policy.provider -ceq 'private-immutable') { return Invoke-PrivateRegistry $Name GET }
    if ($policy.provider -ceq 'nuget.org') { return Get-NuGetOrgHash $Name }
    throw 'Unsupported NuGet provider'
}

function Publish-RegistryFile([string]$Name, [string]$ApiKey) {
    if ($policy.provider -ceq 'private-immutable') {
        Invoke-PrivateRegistry $Name PUT $ApiKey
        return
    }
    if ($policy.provider -cne 'nuget.org') { throw 'Unsupported NuGet provider' }
    $options = @()
    if ($name.EndsWith('.nupkg')) { $options = @('--no-symbols') }
    dotnet nuget push "$root/$name" @options --api-key $ApiKey --source https://api.nuget.org/v3/index.json
}
