$ErrorActionPreference = 'Stop'
Set-Location (Split-Path -Parent $PSScriptRoot)

if (-not (Get-Command git -ErrorAction SilentlyContinue)) {
    $env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
}

# cargo-deny updates its advisory DB with git; after a tools move the DB
# directory can be owned by another account, which git rejects. Trust only
# that directory, for this process only.
$cargoHome = if ($env:CARGO_HOME) { $env:CARGO_HOME } else { Join-Path $HOME '.cargo' }
$env:GIT_CONFIG_COUNT = '1'
$env:GIT_CONFIG_KEY_0 = 'safe.directory'
$env:GIT_CONFIG_VALUE_0 = ((Join-Path $cargoHome 'advisory-dbs') -replace '\\', '/') + '/*'

$steps = @(
    @('fmt',    'cargo', @('fmt', '--all', '--', '--check')),
    @('clippy', 'cargo', @('clippy', '--workspace', '--all-targets', '--', '-D', 'warnings')),
    @('test',   'cargo', @('test', '--workspace')),
    @('wasm32', 'cargo', @('check', '-p', 'studybible-core', '--target', 'wasm32-unknown-unknown')),
    @('deny',   'cargo', @('deny', 'check')),
    @('agent-rules', (Join-Path $PSScriptRoot 'check-agent-rules.ps1'), @())
)

foreach ($s in $steps) {
    Write-Host "==> $($s[0])"
    & $s[1] @($s[2])
    if ($LASTEXITCODE -ne 0) {
        Write-Host "FAILED: $($s[0])" -ForegroundColor Red
        exit $LASTEXITCODE
    }
}
Write-Host 'CI OK' -ForegroundColor Green
