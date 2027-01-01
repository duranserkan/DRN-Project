# Only an explicit registry 404 permits a write. A failed lookup must never look like absence.
function Test-PackageMissing([string]$Name, [string]$Expected) {
    $observed = Get-PublishedHash $Name
    if ($observed -ceq 'absent') { return $true }
    if (!$observed) { throw "No registry result for $Name" }
    if ($observed -cne $Expected) { throw "Registry content differs for $Name" }
    return $false
}

function Get-PendingPackages([Collections.IDictionary]$Expected, [bool]$Recovery) {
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
    $ordered = @($Expected.Keys | Where-Object { $pending -ccontains $_ })
    if ($ordered.Count -ne $pending.Count) { throw 'Unknown or repeated pending release file' }
    return $ordered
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
            Write-Host "Awaiting NuGet.org indexing of $($remaining -join ', ')"
            Start-Sleep -Seconds 15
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
    Write-Host "Verified all $($Expected.Count) published files against the release inventory."
}
