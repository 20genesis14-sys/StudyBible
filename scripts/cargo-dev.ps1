# Explicit Windows Rust development entry point (ADR 0036).
# Ordinary cargo, Flutter hooks, CI and release/F-Droid tooling stay official.
# No param block: forward Cargo's options, including "--", without PS binding.
$ErrorActionPreference = 'Stop'
$cargoArguments = @($args)
if ($cargoArguments.Count -eq 0) { $cargoArguments = @('--help') }

$commands = @(
  'build', 'b', 'check', 'c', 'test', 't', 'clippy', 'fmt', 'run', 'r',
  'doc', 'd', 'metadata', 'tree', 'help', '--help', '-h', '--version', '-V'
)
if ($commands -cnotcontains $cargoArguments[0]) {
  throw 'cargo-dev supports development/inspection commands only; use official cargo for other operations.'
}
foreach ($argument in $cargoArguments) {
  if ($argument -match '^--release(?:=|$)|^-[qv]*r[qv]*$|^--profile(?:=|$)') {
    throw 'cargo-dev rejects release/custom profiles; use official cargo for release builds.'
  }
  if ($argument -match '^--(?:target-dir|build-dir)(?:=|$)') {
    throw 'The fork ignores target/build-directory overrides; use official cargo when these are required.'
  }
}

$repo = Split-Path -Parent $PSScriptRoot
$fork = 'C:\StudyBible-tools\cargo-fork\0.102.0-9\cargo.exe'
$rustup = 'C:\StudyBible-tools\cargo\bin\rustup.exe'
$expectedHash = '5F271E25BF2A8AE1C864812466DFBC81D1AAA81E3255197099383239B4430925'
if (-not (Test-Path -LiteralPath $fork -PathType Leaf)) {
  throw "Pinned development Cargo is missing: $fork. See docs/ENVIRONMENT.md."
}
if ((Get-FileHash -LiteralPath $fork -Algorithm SHA256).Hash -ne $expectedHash) {
  throw 'Development Cargo checksum mismatch; refusing to run an unpinned executable.'
}
if (-not (Test-Path -LiteralPath $rustup -PathType Leaf)) {
  throw "Official rustup is missing: $rustup"
}
$toolchainFile = Join-Path $repo 'apps\studybible-flutter\rust\rust-toolchain.toml'
$channels = @(Select-String -LiteralPath $toolchainFile -Pattern '^\s*channel\s*=\s*"([^"]+)"')
if ($channels.Count -ne 1) { throw 'Expected exactly one pinned Rust toolchain channel.' }
$channel = $channels[0].Matches[0].Groups[1].Value

$settings = @{
  CARGO_HOME = 'C:\StudyBible-tools\cargo'
  RUSTUP_HOME = 'C:\StudyBible-tools\rustup'
  CARGO_FORK_AUTO_UPDATE = '0'
  CARGO_DEV_CRANELIFT = '0'
  Path = 'C:\StudyBible-tools\cargo\bin;' + $env:Path
}
$saved = @{}
foreach ($name in $settings.Keys) {
  $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
}
$exitCode = 1
Push-Location -LiteralPath $repo
try {
  foreach ($name in $settings.Keys) {
    [Environment]::SetEnvironmentVariable($name, $settings[$name], 'Process')
  }
  # PS 5.1 must not turn a native stderr progress line into a terminating error.
  $ErrorActionPreference = 'Continue'
  & $rustup run $channel $fork --config build.gc.enabled=false @cargoArguments
  $exitCode = $LASTEXITCODE
} finally {
  foreach ($name in $saved.Keys) {
    [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process')
  }
  Pop-Location
}
exit $exitCode
