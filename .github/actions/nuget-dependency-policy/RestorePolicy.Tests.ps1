$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/RestorePolicy.ps1"

function Assert-Rejected([scriptblock]$Check) {
    try { & $Check } catch { return }
    throw 'Unsafe restore or audit policy was accepted'
}

$public = @{ provider = 'nuget.org' }
$mirror = @{ provider = 'mirror'; consumerPattern = 'ExampleApp.*' }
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
Assert-RestorePolicy $public $external $false
Assert-RestorePolicy $public ($external.Replace('<clear />', "<!-- local policy -->`n    <clear />`n    ")) $false
Assert-RestorePolicy $mirror $config $true $local @('ExampleApp.Core', 'ExampleApp.Web') -Private $true
Assert-Rejected { Assert-RestorePolicy @{} $external $false }
Assert-Rejected { Assert-RestorePolicy $public $external $false -Private $true }
Assert-Rejected { Assert-RestorePolicy $mirror $config $false }
Assert-Rejected { Assert-RestorePolicy $mirror $external $true }
Assert-Rejected { Assert-RestorePolicy $mirror ($config.Replace($endpoint, 'https://unapproved.example/v3/index.json')) $true }
Assert-Rejected { Assert-RestorePolicy $mirror ($config.Replace('</packageSources>', '<add key="other" value="https://other.example/" /></packageSources>')) $true }
Assert-Rejected { Assert-RestorePolicy $mirror ($config -replace '<auditSources>.*</auditSources>', '') $true }
Assert-Rejected { Assert-RestorePolicy $mirror ($config.Replace('index.json" />', 'index.json/other" />')) $true }
Assert-Rejected { Assert-RestorePolicy $mirror $config $true $local @('Unmapped.Core') }
Assert-Rejected { Assert-RestorePolicy $mirror $config $true ($local.Replace('ExampleApp.*', '*')) @('ExampleApp.Core') }
Assert-Rejected { Assert-RestorePolicy $mirror $config $true $external @('ExampleApp.Core') }
