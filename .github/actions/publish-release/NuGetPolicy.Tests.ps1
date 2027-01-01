$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/NuGetPolicy.ps1"

function Assert-Conflict([scriptblock]$Case, [string]$Reason) {
    try { & $Case }
    catch {
        if ($_.Exception.Message -notlike "*$Reason*") { throw }
        return
    }
    throw "Accepted invalid release: $Reason"
}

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
