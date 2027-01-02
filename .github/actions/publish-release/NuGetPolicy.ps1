# Only an explicit registry 404 permits a write. A failed lookup must never look like absence.
function Test-PackageMissing([string]$Name, [string]$Expected) {
    $observed = Get-PublishedHash $Name
    if ($observed -ceq 'absent') { return $true }
    if (!$observed) { throw "No registry result for $Name" }
    if ($observed -cne $Expected) { throw "Registry content differs for $Name" }
    return $false
}

function Get-PendingPackageFile([Collections.IDictionary]$Expected, [bool]$Recovery) {
    foreach ($name in $Expected.Keys) {
        if (Test-PackageMissing $name $Expected[$name]) {
            $name
        } elseif (!$Recovery) {
            throw "Existing $name requires the original release inventory"
        }
    }
}

function Get-UploadOrder([Collections.IDictionary]$Expected, [string]$PendingJson) {
    $pending = ConvertFrom-Json -InputObject $PendingJson -NoEnumerate
    if ($pending -isnot [array] -or !$pending.Count) { throw 'Expected pending release files' }
    if ($pending.Count -gt $Expected.Count -or @($pending | Where-Object { $_ -isnot [string] }).Count) {
        throw 'Unknown or repeated pending release file'
    }
    $ordered = @($Expected.Keys | Where-Object { $pending -ccontains $_ })
    if ($ordered.Count -ne $pending.Count) { throw 'Unknown or repeated pending release file' }
    return $ordered
}

function Wait-NuGetIndex([int]$Seconds) {
    Start-Sleep -Seconds $Seconds
}

function Wait-PackagePublication([Collections.IDictionary]$Expected) {
    # The caller caps this entire process at 15 minutes. Never retry an upload here.
    $remaining = @($Expected.Keys)
    $waited = $false
    while ($remaining.Count) {
        $remaining = @(foreach ($name in $remaining) {
            if (Test-PackageMissing $name $Expected[$name]) { $name }
        })
        if ($remaining.Count) {
            $waited = $true
            Write-Information "Awaiting registry confirmation for $($remaining.Count) files." -InformationAction Continue
            Wait-NuGetIndex -Seconds 15
        }
    }
    # A symbol verified early can be replaced while another file is indexing.
    if ($waited) {
        foreach ($name in $Expected.Keys) {
            if ($name.EndsWith('.snupkg') -and (Test-PackageMissing $name $Expected[$name])) {
                throw "Previously verified symbols disappeared for $name"
            }
        }
    }
    Write-Information "Verified all $($Expected.Count) published files against the release inventory." -InformationAction Continue
}

# Preserve the inventory order for package pairs, retries and the dependency-ordered upload plan.
function Read-NuGetPolicy([string]$Workspace = $env:GITHUB_WORKSPACE) {
    $actions = Join-Path $Workspace '.github/actions'
    $release = Join-Path $actions 'nuget-pack-all/release.json'
    $inventory = Join-Path $actions 'ci-settings/repository.json'
    foreach ($path in $release, $inventory) {
        if (!(Test-Path -LiteralPath $path -PathType Leaf) -or (realpath -e -- $path) -cne $path) {
            throw 'Invalid NuGet policy path'
        }
    }
    # The release commit fixes slot order. Only private recovery records expose the slots.
    $json = jq -L "$PSScriptRoot/../ci-settings" -sc --slurpfile inventory $inventory '
        include "contract";
        select(length == 1 and ($inventory | length == 1)) | .[0] |
        select(valid_nuget_destination) |
        ($inventory[0].packages | select(valid_release_packages)) as $packages |
        .modules = ($packages | to_entries | map(.key = "slot\(.key + 1)") | from_entries)' $release
    if ($LASTEXITCODE -ne 0 -or !$json) { throw 'Invalid NuGet inventory or destination policy' }
    return $json | ConvertFrom-Json -AsHashtable
}

function Assert-NuGetPolicy([Collections.IDictionary]$Policy, [string]$PrivateRoot) {
    if (!$Policy -or $Policy.provider -isnot [string] -or $Policy.tagPrefix -isnot [string] -or
        $Policy.tagPrefix -cnotmatch '\A(?:[A-Za-z0-9_-]+/)*[A-Za-z0-9_-]+\z' -or
        $Policy.modules -isnot [Collections.IDictionary] -or $Policy.modules.Count -notin (1..64)) {
        throw 'Missing or invalid NuGet release policy'
    }
    $ids = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $aliases = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($alias in $Policy.modules.Keys) {
        $id = $Policy.modules[$alias]
        if ($alias -cnotmatch '\A[A-Za-z][A-Za-z0-9_]{0,63}\z' -or $alias -in 'Count', 'Keys', 'Values' -or !$aliases.Add($alias) -or
            $id -isnot [string] -or $id.Length -gt 100 -or
            $id -cnotmatch '\A[A-Za-z0-9_]+([.-][A-Za-z0-9_]+)*\z' -or !$ids.Add($id)) {
            throw 'Invalid or duplicate NuGet module'
        }
    }
    if ($Policy.provider -ceq 'nuget.org') {
        if ($PrivateRoot -or $Policy.Contains('rootSha256')) { throw 'Unexpected private NuGet destination' }
        return
    }
    if ($Policy.provider -cne 'private-immutable') { throw 'Unsupported NuGet publication capabilities' }
    if ($Policy.modules.Keys | Where-Object { $_ -cnotmatch '\Aslot[1-9][0-9]*\z' }) {
        throw 'Use opaque private NuGet module aliases'
    }
    # Pin the complete HTTPS base, including the feed path. Never accept an index-supplied upload URL.
    if ($PrivateRoot -cnotmatch '\Ahttps://[a-z0-9-]+(?:\.[a-z0-9-]+)+(?::[1-9][0-9]{0,4})?(?:/[A-Za-z0-9_-]+)*\z' -or
        ![Uri]::IsWellFormedUriString($PrivateRoot, [UriKind]::Absolute) -or
        ([Uri]$PrivateRoot).Host -match '(^|\.)nuget\.org\z' -or
        $Policy.rootSha256 -isnot [string] -or $Policy.rootSha256 -cnotmatch '\A[a-f0-9]{64}\z' -or
        [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($PrivateRoot))) -ine $Policy.rootSha256) {
        throw 'Unapproved private NuGet destination'
    }
}

function Assert-NuGetCredentialSet([string]$Provider, [bool]$PublicUser, [bool]$PrivateRead, [bool]$PrivateWrite) {
    if ($Provider -ceq 'nuget.org' -and $PublicUser -and !$PrivateRead -and !$PrivateWrite) { return }
    if ($Provider -ceq 'private-immutable' -and !$PublicUser -and $PrivateRead -and $PrivateWrite) { return }
    throw 'Missing or conflicting NuGet credentials'
}
