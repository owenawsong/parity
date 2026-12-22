# Import only the reviewed native runtime from a local directory. This script
# never launches the source, registers a device or modifies an installed app.
param([Parameter(Mandatory)][string]$Source, [string]$Receipt)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ParityPackaging.ps1')
$root = Split-Path -Parent $PSScriptRoot
$manifest = Get-Content -Raw -LiteralPath (Join-Path $root 'native/parity-runtime.json') | ConvertFrom-Json
if ($Receipt -and (Get-FileHash -Algorithm SHA256 -LiteralPath $Receipt).Hash -ne $manifest.sha256) {
    throw 'The upstream release receipt did not match native/parity-runtime.json.'
}
$sourcePath = (Resolve-Path -LiteralPath $Source).Path
Assert-ParityRuntime -Directory $sourcePath
$out = Join-Path $root '.build/native/verified'
if (Test-Path -LiteralPath $out) {
    Assert-ParityRuntime -Directory $out
} else {
    $stage = Join-Path $root ('.build/native/stage-' + [guid]::NewGuid().ToString('N'))
    [IO.Directory]::CreateDirectory((Join-Path $stage 'models')) | Out-Null
    foreach ($path in $manifest.files.PSObject.Properties.Name) {
        [IO.File]::Copy((Join-Path $sourcePath $path), (Join-Path $stage $path))
    }
    Assert-ParityRuntime -Directory $stage
    [IO.Directory]::Move($stage, $out)
}
Write-Output $out
