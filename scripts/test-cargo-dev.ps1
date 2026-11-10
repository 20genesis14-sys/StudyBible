# Integration checks for the installed Windows development wrapper (ADR 0036).
$ErrorActionPreference = 'Stop'
$wrapper = Join-Path $PSScriptRoot 'cargo-dev.ps1'
$launcher = 'C:\StudyBible-tools\cargo\bin\cargo-dev.cmd'
$powershell = Join-Path $PSHOME 'powershell.exe'

function Assert-Child([string[]]$Arguments, [string]$Expected, [bool]$Success) {
  $ErrorActionPreference = 'Continue'
  $output = & $powershell -NoProfile -ExecutionPolicy Bypass -File $wrapper @Arguments 2>&1
  $code = $LASTEXITCODE
  $ErrorActionPreference = 'Stop'
  if (($code -eq 0) -ne $Success -or ($output -join "`n") -notmatch $Expected) {
    throw "Unexpected result ($code) for $Arguments`: $output"
  }
  Write-Output "OK: $($Arguments -join ' ') [exit $code]"
}

Assert-Child @('--version', '--verbose') 'huacnlee/cargo 0\.102\.0-9' $true
foreach ($arguments in @(
  @('build', '--release'),
  @('b', '-r'),
  @('build', '-qvr'),
  @('test', '--profile=release'),
  @('build', '--profile', 'dev'),
  @('build', '--target-dir=elsewhere'),
  @('build', '--build-dir', 'elsewhere'),
  @('install', 'something'),
  @('+nightly', 'check')
)) {
  Assert-Child $arguments 'official cargo' $false
}
Assert-Child @('check', '-p', '__studybible_dev_missing_package__', '--offline') 'did not match any packages' $false

$names = @('CARGO_HOME','RUSTUP_HOME','CARGO_FORK_AUTO_UPDATE','CARGO_DEV_CRANELIFT','Path')
$original = @{}
foreach ($name in $names) {
  $original[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
}
$location = (Get-Location).Path
try {
  $env:CARGO_HOME = '__cargo_dev_restore_sentinel__'
  $env:CARGO_FORK_AUTO_UPDATE = 'restore-sentinel'
  $before = @{}
  foreach ($name in $names) {
    $before[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
  }
  foreach ($call in @(
    @{ Arguments = @('--version'); ExitCode = 0 },
    @{ Arguments = @('check', '-p', '__studybible_dev_missing_package__', '--offline'); ExitCode = 101 }
  )) {
    $callArguments = $call.Arguments
    & $wrapper @callArguments
    if ($LASTEXITCODE -ne $call.ExitCode) { throw 'In-process exit code not preserved' }
    foreach ($name in $names) {
      if ([Environment]::GetEnvironmentVariable($name, 'Process') -cne $before[$name]) {
        throw "Caller environment changed: $name"
      }
    }
    if ((Get-Location).Path -cne $location) { throw 'Caller directory changed' }
  }
  Write-Output 'OK: caller environment and directory restored after success and failure'
} finally {
  foreach ($name in $original.Keys) {
    [Environment]::SetEnvironmentVariable($name, $original[$name], 'Process')
  }
}

$version = & $launcher --version
if ($LASTEXITCODE -ne 0 -or ($version -join "`n") -notmatch 'huacnlee/cargo 0\.102\.0-9') {
  throw 'Local cargo-dev.cmd did not invoke the pinned fork'
}
Write-Output 'CARGO-DEV INTEGRATION OK'
