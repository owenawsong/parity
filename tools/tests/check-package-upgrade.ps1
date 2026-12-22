# Compare a staged desktop upgrade to a clean extraction of the same candidate.
# All three inputs are read-only. No driver, live profile or registry is touched.
param(
    [Parameter(Mandatory)][string]$PreviousDesktop,
    [Parameter(Mandatory)][string]$CandidateDesktop,
    [Parameter(Mandatory)][string]$CandidateZip
)
$ErrorActionPreference = 'Stop'
$previous = (Get-Item -LiteralPath $PreviousDesktop).FullName
$clean = (Get-Item -LiteralPath $CandidateDesktop).FullName
$archive = (Get-Item -LiteralPath $CandidateZip).FullName
$root = Join-Path ([IO.Path]::GetTempPath()) ('parity-upgrade-' + [Guid]::NewGuid().ToString('N'))
$stage = Join-Path $root 'desktop'
$package = Join-Path $root 'package'
$before = Get-Content -LiteralPath (Join-Path $previous 'parity-installed.json') -Raw | ConvertFrom-Json
$after = Get-Content -LiteralPath (Join-Path $clean 'parity-installed.json') -Raw | ConvertFrom-Json
if ($before.product -ne 'Parity' -or $after.product -ne 'Parity' -or !$after.files.Count) { throw 'Expected two Parity desktop inventories.' }
if (Get-ChildItem -LiteralPath $previous -Recurse -Force -Attributes ReparsePoint | Select-Object -First 1) {
    throw 'Use a clean extraction without filesystem links.'
}
[IO.Directory]::CreateDirectory($root) | Out-Null
Copy-Item -LiteralPath $previous -Destination $stage -Recurse
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::ExtractToDirectory($archive, $package)
$install = Join-Path $package 'Install-Parity.ps1'
$sentinel = Join-Path $stage 'user-note.txt'
Set-Content -LiteralPath $sentinel -Value 'keep'
$old = (Get-Item -LiteralPath (Join-Path $stage 'Pairside.dll')).VersionInfo.FileVersion
$expected = @{}
foreach ($entry in $after.files) { $expected[$entry.path] = $entry.sha256 }
foreach ($file in 'parity-installed.json','Uninstall-Parity.ps1') {
    $expected[$file] = (Get-FileHash -LiteralPath (Join-Path $clean $file)).Hash
}
foreach ($pass in 'upgrade','repeat') {
    & $install -StageDirectory $stage | Out-Host
    foreach ($name in $expected.Keys) {
        if ((Get-FileHash -LiteralPath (Join-Path $stage $name)).Hash -ne $expected[$name]) {
            throw "Unexpected file after $pass on $name"
        }
    }
    if ((Get-Content -LiteralPath $sentinel) -ne 'keep') { throw 'User file lost.' }
    $files = @(Get-ChildItem -LiteralPath $stage -File -Recurse -Force)
    if ($files.Count -ne $expected.Count + 1) { throw "Unexpected files remained after $pass." }
    $new = (Get-Item -LiteralPath (Join-Path $stage 'Pairside.dll')).VersionInfo.FileVersion
    Write-Output "Passed $pass from $old to $new. All $($expected.Count) files match a clean installation."
}
$uninstall = Join-Path $stage 'Uninstall-Parity.ps1'
& $uninstall -StageDirectory $stage
$left = @(Get-ChildItem -LiteralPath $stage -File -Recurse -Force)
if ($left.Count -ne 1 -or $left[0].FullName -ne $sentinel) { throw 'Removal did not preserve just the user file.' }
Write-Output 'Passed staged removal after upgrade. User file preserved.'
Write-Output "Staging directory $root"
