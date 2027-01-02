# These are the only supported restore topologies. The isolated alias is resolved inside the
# build network. The gateway owns authentication, upstream allowlists and redirect rejection.
function Assert-RestorePolicy([Collections.IDictionary]$Policy, [string]$Config, [string]$MirrorRunner,
                              [string]$Consumers, [string[]]$ReleaseIds, [bool]$Private = $false) {
    $provider = $Policy.provider
    if ($provider -isnot [string]) { throw 'Missing NuGet restore provider' }
    if ($provider -ceq 'nuget.org' -and !$Private) {
        $source = 'https://api.nuget.org/v3/index.json'
    } elseif ($provider -ceq 'mirror' -and ![string]::IsNullOrWhiteSpace($MirrorRunner) -and
              $Policy.isolatedRunners -is [array] -and $Policy.isolatedRunners.Contains($MirrorRunner)) {
        $source = 'https://packages.ci.test/v3/index.json'
    } else {
        throw 'No approved secretless restore and audit path on this runner'
    }

    $remote = "<add key=""$provider"" value=""$source"" protocolVersion=""3"" />"
    $mapping = "<packageSource key=""$provider""><package pattern=""*"" /></packageSource>"
    $audit = "<auditSources><clear /><add key=""$provider"" value=""$source"" /></auditSources>"
    # The original public file inherits audit data from its sole package source.
    $rootAudit = if ($provider -ceq 'mirror') { $audit }
    Assert-SourceDocument $Config @"
<configuration>
  <packageSources><clear />$remote</packageSources>
  <packageSourceMapping><clear />$mapping</packageSourceMapping>
  $rootAudit
</configuration>
"@
    if (!$Consumers -and !$ReleaseIds) { return }
    $pattern = $Policy.consumerPattern
    if (!$Consumers -or !$ReleaseIds.Count -or $pattern -isnot [string] -or
        $pattern -cnotmatch '\A[A-Za-z0-9_][A-Za-z0-9_.-]*\.\*\z' -or
        @($ReleaseIds | Where-Object { $_ -notlike $pattern }).Count) {
        throw 'Every release package must resolve only from the local consumer feed'
    }
    Assert-SourceDocument $Consumers @"
<configuration>
  <packageSources><clear /><add key="release" value="%RUNNER_TEMP%/release-feed" />$remote</packageSources>
  <packageSourceMapping><clear />
    <packageSource key="release"><package pattern="$pattern" /></packageSource>$mapping
  </packageSourceMapping>
  $audit
</configuration>
"@
}

function Assert-SourceDocument([string]$Xml, [string]$Expected) {
    $settings = [Xml.XmlReaderSettings]::new()
    $settings.DtdProcessing = [Xml.DtdProcessing]::Prohibit
    $settings.IgnoreComments = $true
    $settings.IgnoreWhitespace = $true
    $settings.MaxCharactersInDocument = 16384
    $reader = [Xml.XmlReader]::Create([IO.StringReader]::new($Xml), $settings)
    try {
        $actual = [Xml.Linq.XDocument]::Load($reader)
        if (![Xml.Linq.XNode]::DeepEquals($actual, [Xml.Linq.XDocument]::Parse($Expected))) {
            throw 'Unexpected source policy'
        }
    } catch {
        throw 'NuGet sources, mappings or audit destinations differ from trusted policy'
    } finally {
        $reader.Dispose()
    }
}
