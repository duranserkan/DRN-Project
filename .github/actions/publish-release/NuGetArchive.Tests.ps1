$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/NuGetArchive.ps1"
. "$PSScriptRoot/NuGetPolicy.ps1"

# Use the first declared package pair. Never edit the release feed.
$policy = Read-NuGetPolicy
$id = @($policy.modules.Values)[0]
$version = $env:RELEASE_VERSION
$base = Join-Path $env:RUNNER_TEMP "release-feed/$id.$version"
$primary = "$base.nupkg"
$symbols = "$base.snupkg"
if (@(Assert-PackagePair $primary $symbols $id $version).Count) { throw 'Unexpected output from package validation' }

function Assert-InvalidPair([string]$Package, [string]$DebugFile, [string]$Reason, [string]$ExpectedVersion = $version) {
    try { Assert-PackagePair $Package $DebugFile $id $ExpectedVersion }
    catch {
        if (!$_.Exception.Message.Contains($Reason)) { throw }
        return
    }
    throw "Accepted invalid package pair. Expected $Reason"
}

Assert-InvalidPair $primary $primary 'Expected a SymbolsPackage'
Assert-InvalidPair $symbols $symbols 'Unexpected SymbolsPackage'
Assert-InvalidPair $primary $symbols 'Package identity mismatch' "$version-other"

$releaseCommit = $env:GITHUB_SHA
try {
    $env:GITHUB_SHA = '0' * 40
    Assert-InvalidPair $primary $symbols 'Missing or incorrect release commit in package description'
} finally { $env:GITHUB_SHA = $releaseCommit }

$temporary = [IO.Directory]::CreateTempSubdirectory()
try {
    $packageCopy = Join-Path $temporary.FullName "$id.$version.nupkg"
    # A consistent footer across all three files must still match the release commit.
    foreach ($field in 'Author', 'Date') {
        [IO.File]::Copy($primary, $packageCopy, $true)
        $package = [IO.Compression.ZipFile]::Open($packageCopy, [IO.Compression.ZipArchiveMode]::Update)
        try {
            foreach ($name in "$id.nuspec", 'README.md', 'RELEASE-NOTES.md') {
                $entry = $package.GetEntry($name)
                $reader = [IO.StreamReader]::new($entry.Open())
                try { $content = $reader.ReadToEnd() } finally { $reader.Dispose() }
                $entry.Delete()
                $writer = [IO.StreamWriter]::new($package.CreateEntry($name).Open())
                try { $writer.Write($content.Replace("${field}: ", "${field}: incorrect ")) }
                finally { $writer.Dispose() }
            }
        } finally { $package.Dispose() }
        Assert-InvalidPair $packageCopy $symbols 'Missing or incorrect release commit in package description'
    }
    foreach ($name in 'README.md', 'RELEASE-NOTES.md') {
        [IO.File]::Copy($primary, $packageCopy, $true)
        $package = [IO.Compression.ZipFile]::Open($packageCopy, [IO.Compression.ZipArchiveMode]::Update)
        try {
            $package.GetEntry($name).Delete()
            $null = $package.CreateEntry($name)
        } finally { $package.Dispose() }
        Assert-InvalidPair $packageCopy $symbols "Incorrect release commit in $name"
    }
    [IO.File]::Copy($primary, $packageCopy, $true)
    $package = [IO.Compression.ZipFile]::Open($packageCopy, [IO.Compression.ZipArchiveMode]::Update)
    try {
        $library = $package.Entries | Where-Object { $_.Name -ceq "$id.dll" } | Select-Object -First 1
        $directory = [IO.Path]::GetDirectoryName($library.FullName)
        $null = $package.CreateEntry("$directory/Extra.dll")
    } finally { $package.Dispose() }
    Assert-InvalidPair $packageCopy $symbols 'Missing library PDB'

    $package = [IO.Compression.ZipFile]::Open($packageCopy, [IO.Compression.ZipArchiveMode]::Update)
    try {
        $package.GetEntry("$directory/$id.dll").Delete()
        $null = $package.CreateEntry("$directory/nested/$id.dll")
    } finally { $package.Dispose() }
    Assert-InvalidPair $packageCopy $symbols 'Missing library for'

    $copy = Join-Path $temporary.FullName "$id.$version.snupkg"
    foreach ($reason in 'Disallowed symbol entry', 'Ambiguous archive path', 'Missing library PDB',
        'Unmatched PDB', 'Invalid portable PDB', 'PDB identity mismatch', 'PDB checksum mismatch') {
        [IO.File]::Copy($symbols, $copy, $true)
        $archive = [IO.Compression.ZipFile]::Open($copy, [IO.Compression.ZipArchiveMode]::Update)
        try {
            $pdb = $archive.Entries | Where-Object { $_.FullName -clike "lib/*/$id.pdb" } | Select-Object -First 1
            switch ($reason) {
                'Disallowed symbol entry' { $null = $archive.CreateEntry('extra.dll') }
                'Ambiguous archive path' { $null = $archive.CreateEntry($pdb.FullName) }
                'Missing library PDB' { $pdb.Delete() }
                'Unmatched PDB' { $null = $archive.CreateEntry("misplaced/$id.pdb") }
                'Invalid portable PDB' {
                    $stream = $pdb.Open()
                    try { $stream.SetLength(1) }
                    finally { $stream.Dispose() }
                }
                'PDB identity mismatch' {
                    # Alter only the ID bytes excluded from the checksum.
                    $stream = $pdb.Open()
                    try {
                        $provider = [Reflection.Metadata.MetadataReaderProvider]::FromPortablePdbStream(
                            $stream, [Reflection.Metadata.MetadataStreamOptions]::LeaveOpen)
                        try { $offset = $provider.GetMetadataReader().DebugMetadataHeader.IdStartOffset }
                        finally { $provider.Dispose() }
                        $stream.Position = $offset
                        $value = $stream.ReadByte()
                        $stream.Position = $offset
                        $stream.WriteByte($value -bxor 1)
                    } finally { $stream.Dispose() }
                }
                'PDB checksum mismatch' {
                    # Preserve the metadata and ID. Only the full content checksum should fail.
                    $stream = $pdb.Open()
                    try {
                        $stream.Position = $stream.Length
                        $stream.WriteByte(0)
                    } finally { $stream.Dispose() }
                }
            }
        } finally { $archive.Dispose() }
        Assert-InvalidPair $primary $copy $reason
    }
} finally { $temporary.Delete($true) }
