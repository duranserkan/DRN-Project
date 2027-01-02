$apps = ConvertFrom-Json -InputObject $env:FRONTENDS -NoEnumerate
# Resolve repository-relative records on the runner where Sonar indexes the modules.
$sourceRoot = (Get-Location).ProviderPath
$normalized = foreach ($app in $apps) {
  $directory = Join-Path $env:REPORT_DIRECTORY 'incoming'
  if ($apps.Count -gt 1) {
    $directory = Join-Path $directory "$($app.artifact)-coverage-attempt-$($app.attempt)"
  }
  $report = Join-Path $directory 'coverage-frontend.info'
  if (!(Test-Path -LiteralPath $report -PathType Leaf) -or (realpath -e -- $report) -cne $report) {
    throw "Expected a regular merged LCOV report"
  }
  $prefix = (Join-Path $sourceRoot $app.frontend) + [IO.Path]::DirectorySeparatorChar
  $hasSource = $false
  $hasLineCoverage = $false
  foreach ($line in [IO.File]::ReadLines($report)) {
    if ($line.StartsWith('SF:')) {
      if ($hasSource) { throw "Unterminated LCOV record" }
      $source = $line.Substring(3)
      if ([IO.Path]::IsPathRooted($source)) { throw "Expected repository-relative LCOV source" }
      $absolute = [IO.Path]::GetFullPath($source, $sourceRoot)
      if (!$absolute.StartsWith($prefix, [StringComparison]::Ordinal) -or
          !(Test-Path -LiteralPath $absolute -PathType Leaf) -or (realpath -e -- $absolute) -cne $absolute) {
        throw "Unresolved LCOV source for $($app.name)"
      }
      $hasSource = $true
      "SF:$absolute"
    } else {
      if ($line -ceq 'end_of_record') { $hasSource = $false }
      if ($line.StartsWith('DA:')) {
        if (!$hasSource -or $line -cnotmatch '^DA:[1-9][0-9]*,[0-9]+(,.*)?$') {
          throw "Invalid LCOV line coverage record"
        }
        $hasLineCoverage = $true
      }
      $line
    }
  }
  if ($hasSource) { throw "Unterminated LCOV record" }
  if (!$hasLineCoverage) { throw "Expected line coverage for $($app.name)" }
}
[IO.File]::WriteAllLines((Join-Path $env:REPORT_DIRECTORY 'normalized.info'), [string[]]$normalized)
