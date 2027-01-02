function Assert-ReleaseCommitInfo([IO.Compression.ZipArchive]$Archive, [Xml.XmlElement]$Metadata) {
    $description = $Metadata.SelectSingleNode('*[local-name()="description"]').InnerText
    if ($env:GITHUB_SHA -cnotmatch '\A[0-9a-f]{40}\z' -or
        !$description -or !$description.TrimEnd().EndsWith("Hash: $env:GITHUB_SHA", [StringComparison]::Ordinal)) {
        throw 'Missing or incorrect release commit in package description'
    }
    # The release checkout is the working directory even when the registry fixture redirects GITHUB_WORKSPACE.
    $lines = git --no-replace-objects log -1 --format='## Commit Info  %nAuthor: %an  %nDate: %ai  %nHash: %H' $env:GITHUB_SHA --
    $footer = "`n" + ($lines -join "`n")
    if ($LASTEXITCODE -ne 0 -or $lines.Count -ne 4 -or
        !$description.TrimEnd().EndsWith($footer, [StringComparison]::Ordinal)) {
        throw 'Missing or incorrect release commit in package description'
    }
    foreach ($name in 'README.md', 'RELEASE-NOTES.md') {
        $entry = $Archive.GetEntry($name)
        if (!$entry) { throw "Missing release document $name" }
        $reader = [IO.StreamReader]::new($entry.Open())
        try {
            if (!$reader.ReadToEnd().TrimEnd().EndsWith($footer, [StringComparison]::Ordinal)) {
                throw "Incorrect release commit in $name"
            }
        } finally { $reader.Dispose() }
    }
}

# Both package formats use the same nuspec filename and identity.
function Assert-PackageManifest([IO.Compression.ZipArchive]$Archive, [string]$Id, [string]$Version, [bool]$IsSymbols) {
    $spec = @($Archive.Entries | Where-Object { $_.FullName -like '*.nuspec' })
    if ($spec.Count -ne 1 -or $spec[0].FullName -cne "$Id.nuspec") { throw "Unexpected nuspec for $Id" }

    $stream = $spec[0].Open()
    try {
        $reader = [Xml.XmlReader]::Create($stream)
        try {
            $document = [Xml.XmlDocument]::new()
            $document.Load($reader)
        } finally { $reader.Dispose() }
    } finally { $stream.Dispose() }

    $metadata = $document.SelectNodes('/*[local-name()="package"]/*[local-name()="metadata"]')
    if ($metadata.Count -ne 1) { throw "Expected a single package metadata element for $Id" }
    $ids = $metadata[0].SelectNodes('*[local-name()="id"]')
    $versions = $metadata[0].SelectNodes('*[local-name()="version"]')
    if ($ids.Count -ne 1 -or $ids[0].InnerText -cne $Id -or
        $versions.Count -ne 1 -or $versions[0].InnerText -cne $Version) {
        throw "Package identity mismatch for $Id $Version"
    }
    $types = $metadata[0].SelectNodes('*[local-name()="packageTypes"]/*[local-name()="packageType"]')
    if ($IsSymbols) {
        if ($types.Count -ne 1 -or $types[0].GetAttribute('name') -cne 'SymbolsPackage') {
            throw "Expected a SymbolsPackage for $Id"
        }
    } elseif ($types | Where-Object { $_.GetAttribute('name') -eq 'SymbolsPackage' }) {
        throw "Unexpected SymbolsPackage in primary package for $Id"
    } else {
        Assert-ReleaseCommitInfo $Archive $metadata[0]
    }

    $paths = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in $Archive.Entries) {
        if (!$paths.Add($entry.FullName) -or $entry.FullName -match '\\|^/|//|(^|/)\.{1,2}(/|$)') {
            throw "Ambiguous archive path in $Id"
        }
        if ($entry.Name -eq '' -and $entry.Length -eq 0) { continue }
        if ($IsSymbols -and [IO.Path]::GetExtension($entry.Name) -notin '.pdb', '.nuspec', '.xml', '.psmdcp', '.rels', '.p7s') {
            throw "Disallowed symbol entry in $Id"
        }
    }
}

# PEReader and MetadataReaderProvider require seekable streams.
function Read-PackageEntry([IO.Compression.ZipArchiveEntry]$Entry) {
    $bytes = [byte[]]::new($Entry.Length)
    $stream = $Entry.Open()
    try { $stream.ReadExactly($bytes, 0, $bytes.Length) }
    finally { $stream.Dispose() }
    return ,$bytes
}

function Assert-PortablePdb([IO.Compression.ZipArchiveEntry]$Library, [IO.Compression.ZipArchiveEntry]$Symbols) {
    $pe = $provider = $null
    try {
        $pe = [Reflection.PortableExecutable.PEReader]::new([IO.MemoryStream]::new((Read-PackageEntry $Library)))
        $bytes = Read-PackageEntry $Symbols
        $provider = [Reflection.Metadata.MetadataReaderProvider]::FromPortablePdbStream([IO.MemoryStream]::new($bytes))
        $header = $provider.GetMetadataReader().DebugMetadataHeader
        $directory = $pe.ReadDebugDirectory()
        $codeView = @($directory | Where-Object IsPortableCodeView)
        $checksum = @($directory | Where-Object { $_.Type -eq 'PdbChecksum' })
        if ($codeView.Count -ne 1 -or $checksum.Count -ne 1) { throw 'Missing or ambiguous debug records' }

        # The portable ID consists of the CodeView GUID and the directory entry timestamp.
        $identity = [Reflection.Metadata.BlobContentId]::new($header.Id)
        if ($identity.Guid -ne $pe.ReadCodeViewDebugDirectoryData($codeView[0]).Guid -or
            $identity.Stamp -ne $codeView[0].Stamp) { throw 'PDB identity mismatch' }

        # The PE/COFF checksum covers a copy of the portable PDB with its 20-byte ID zeroed.
        $expected = $pe.ReadPdbChecksumDebugDirectoryData($checksum[0])
        [Array]::Clear($bytes, $header.IdStartOffset, 20)
        [byte[]]$actual = switch -CaseSensitive ($expected.AlgorithmName) {
            'SHA256' { [Security.Cryptography.SHA256]::HashData($bytes) }
            'SHA384' { [Security.Cryptography.SHA384]::HashData($bytes) }
            'SHA512' { [Security.Cryptography.SHA512]::HashData($bytes) }
            default { throw 'Unsupported PDB checksum algorithm' }
        }
        if ([Convert]::ToHexString($actual) -cne [Convert]::ToHexString([byte[]]@($expected.Checksum))) {
            throw 'PDB checksum mismatch'
        }
    } catch {
        throw "Invalid portable PDB $($Symbols.FullName). $($_.Exception.Message)"
    } finally {
        if ($provider) { $provider.Dispose() }
        if ($pe) { $pe.Dispose() }
    }
}

function Assert-PackagePair([string]$Primary, [string]$Symbols, [string]$Id, [string]$Version) {
    $package = [IO.Compression.ZipFile]::OpenRead($Primary)
    $debug = $null
    try {
        $debug = [IO.Compression.ZipFile]::OpenRead($Symbols)
        Assert-PackageManifest $package $Id $Version $false
        Assert-PackageManifest $debug $Id $Version $true

        # Analyzer DLLs outside lib/ may ship without separate symbols.
        $libraries = @($package.Entries | Where-Object { $_.FullName -cmatch '\Alib/[^/]+/[^/]+\.dll\z' })
        if ($libraries.Name -cnotcontains "$Id.dll") { throw "Missing library for $Id" }
        foreach ($library in $libraries) {
            if (!$debug.GetEntry([IO.Path]::ChangeExtension($library.FullName, '.pdb'))) {
                throw "Missing library PDB for $($library.FullName)"
            }
        }
        foreach ($pdb in $debug.Entries | Where-Object { $_.Name -like '*.pdb' }) {
            $assembly = $package.GetEntry([IO.Path]::ChangeExtension($pdb.FullName, '.dll'))
            if (!$assembly) { throw "Unmatched PDB $($pdb.FullName)" }
            Assert-PortablePdb $assembly $pdb
        }
    } finally {
        if ($debug) { $debug.Dispose() }
        $package.Dispose()
    }
}
