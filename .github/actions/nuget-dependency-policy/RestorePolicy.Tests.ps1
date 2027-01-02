$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/RestorePolicy.ps1"

function Assert-Rejected([scriptblock]$Check) {
    try { & $Check } catch { return }
    throw 'Unsafe restore or audit policy was accepted'
}

$public = @{ provider = 'nuget.org' }
$runner = 'example-validation-1'
$mirror = @{ provider = 'mirror'; consumerPattern = 'ExampleApp.*'; isolatedRunners = @($runner) }
$endpoint = 'https://packages.ci.test/v3/index.json'
$config = @"
<configuration>
  <packageSources><clear /><add key="mirror" value="$endpoint" protocolVersion="3" /></packageSources>
  <packageSourceMapping><clear /><packageSource key="mirror"><package pattern="*" /></packageSource></packageSourceMapping>
  <auditSources><clear /><add key="mirror" value="$endpoint" /></auditSources>
</configuration>
"@
$local = $config.Replace('<packageSources><clear />', '<packageSources><clear /><add key="release" value="%RUNNER_TEMP%/release-feed" />').
    Replace('<packageSourceMapping><clear />', '<packageSourceMapping><clear /><packageSource key="release"><package pattern="ExampleApp.*" /></packageSource>')
$external = $config.Replace('mirror', 'nuget.org').Replace($endpoint, 'https://api.nuget.org/v3/index.json') -replace '<auditSources>.*</auditSources>', ''
Assert-RestorePolicy $public $external ''
Assert-RestorePolicy $public ($external.Replace('<clear />', "<!-- local policy -->`n    <clear />`n    ")) ''
Assert-RestorePolicy $mirror $config $runner $local @('ExampleApp.Core', 'ExampleApp.Web') -Private $true
Assert-Rejected { Assert-RestorePolicy @{} $external '' }
Assert-Rejected { Assert-RestorePolicy $public $external '' -Private $true }
Assert-Rejected { Assert-RestorePolicy $mirror $config '' }
Assert-Rejected { Assert-RestorePolicy $mirror $config 'example-validation-2' }
Assert-Rejected { Assert-RestorePolicy $mirror $config 'EXAMPLE-VALIDATION-1' }
# A caller can set the workflow flag. Only the trusted policy can approve the runner.
Assert-Rejected { Assert-RestorePolicy @{ provider = 'mirror' } $config $runner -Private $true }
Assert-Rejected { Assert-RestorePolicy @{ provider = 'mirror'; isolatedRunners = $runner } $config $runner }
Assert-Rejected { Assert-RestorePolicy $mirror $external $runner }
Assert-Rejected { Assert-RestorePolicy $mirror ($config.Replace($endpoint, 'https://unapproved.example/v3/index.json')) $runner }
Assert-Rejected { Assert-RestorePolicy $mirror ($config.Replace('</packageSources>', '<add key="other" value="https://other.example/" /></packageSources>')) $runner }
Assert-Rejected { Assert-RestorePolicy $mirror ($config -replace '<auditSources>.*</auditSources>', '') $runner }
Assert-Rejected { Assert-RestorePolicy $mirror ($config.Replace('index.json" />', 'index.json/other" />')) $runner }
Assert-Rejected { Assert-RestorePolicy $mirror $config $runner $local @('Unmapped.Core') }
Assert-Rejected { Assert-RestorePolicy $mirror $config $runner ($local.Replace('ExampleApp.*', '*')) @('ExampleApp.Core') }
Assert-Rejected { Assert-RestorePolicy $mirror $config $runner $external @('ExampleApp.Core') }
