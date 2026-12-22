# Exercise the real installer in an isolated directory. Never touch a running app or service.
$ErrorActionPreference = 'Stop'
$root = Join-Path ([IO.Path]::GetTempPath()) ('parity-update-test-' + [guid]::NewGuid().ToString('N'))
$app = Join-Path $root 'app'
$target = Join-Path $root 'desktop'
$script = Join-Path $root 'Install-Parity.ps1'
$meta = Join-Path $target 'parity-installed.json'
$exe = Join-Path $target 'Pairside.exe'
$asset = Join-Path $target 'web/test.js'
$retired = Join-Path $target 'legacy.dll'
$oldAsset = Join-Path $target 'web/old.js'
$custom = Join-Path $target 'web/custom.css'
$introduced = Join-Path $target 'web/new.js'
$uninstall = Join-Path $target 'Uninstall-Parity.ps1'
[IO.Directory]::CreateDirectory((Join-Path $app 'web')) | Out-Null
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../install-pairside-desktop.ps1') -Destination $script
function New-TestPackage([string]$Version) {
    [IO.File]::WriteAllText((Join-Path $app 'Pairside.exe'), $Version)
    [IO.File]::WriteAllText((Join-Path $app 'web/test.js'), $Version)
    [IO.File]::WriteAllText((Join-Path $root 'Uninstall-Parity.ps1'), $Version)
    $paths = @('Pairside.exe', 'web\test.js')
    if ($Version -eq 'one') {
        $paths += 'legacy.dll', 'web\custom.css', 'web\old.js'
        [IO.File]::WriteAllText((Join-Path $app 'legacy.dll'), $Version)
        [IO.File]::WriteAllText((Join-Path $app 'web/custom.css'), $Version)
        [IO.File]::WriteAllText((Join-Path $app 'web/old.js'), $Version)
    } else {
        $paths += 'web\new.js'
        [IO.File]::Delete((Join-Path $app 'legacy.dll'))
        [IO.File]::Delete((Join-Path $app 'web/custom.css'))
        [IO.File]::Delete((Join-Path $app 'web/old.js'))
        [IO.File]::WriteAllText((Join-Path $app 'web/new.js'), $Version)
    }
    $files = @(foreach ($path in $paths) {
        @{ path = $path; sha256 = (Get-FileHash -LiteralPath (Join-Path $app $path)).Hash }
    })
    $manifest = @{product='Parity'; schema=1; bluetooth='parity'; files=$files}
    [IO.File]::WriteAllText((Join-Path $root 'manifest.json'), ($manifest | ConvertTo-Json -Depth 5))
}
function Invoke-TestUpdate {
    & $script -StageDirectory $target -RegisterUninstall | Out-Null
}
function Assert-Version([string]$Version) {
    foreach ($file in $exe, $asset, $uninstall) {
        if ([IO.File]::ReadAllText($file) -ne $Version) { throw "Unexpected version in $file" }
    }
    if ((Get-Content -LiteralPath $meta -Raw | ConvertFrom-Json).files[0].sha256 -ne (Get-FileHash -LiteralPath $exe).Hash) {
        throw 'Inventory mismatch.'
    }
    if (Get-ChildItem -LiteralPath $root -Force -Filter '.pairside-update-*') { throw 'Staging leak.' }
    if ($Version -eq 'one') {
        if ([IO.File]::ReadAllText($retired) -ne 'one' -or [IO.File]::ReadAllText($oldAsset) -ne 'one' -or
            [IO.File]::Exists($introduced)) { throw 'Incomplete rollback.' }
    } elseif ([IO.File]::Exists($retired) -or [IO.File]::Exists($oldAsset) -or [IO.File]::ReadAllText($introduced) -ne $Version) {
        throw 'The upgrade left obsolete files or missed new ones.'
    }
}
New-TestPackage 'one'
$zipTarget = Join-Path $root 'standalone'
& $script -StageDirectory $zipTarget | Out-Null
if ([IO.File]::Exists((Join-Path $zipTarget 'Uninstall-Parity.ps1'))) { throw 'A fresh ZIP install acquired Setup registration files.' }
Invoke-TestUpdate
Assert-Version 'one'
$sentinel = Join-Path $target 'personal.txt'
[IO.File]::WriteAllText($sentinel, 'keep')
$stamp = [IO.File]::GetLastWriteTimeUtc($exe)
Invoke-TestUpdate
if ([IO.File]::GetLastWriteTimeUtc($exe) -ne $stamp) { throw 'Rewrote an unchanged executable.' }
[IO.File]::WriteAllText($custom, 'user edits')
# A damaged old inventory must never authorize changes outside the install root.
$outside = Join-Path $root 'outside.txt'
[IO.File]::WriteAllText($outside, 'outside')
$previous = Get-Content -LiteralPath $meta -Raw | ConvertFrom-Json
$previous.files += @{ path = '..\outside.txt'; sha256 = (Get-FileHash -LiteralPath $outside).Hash }
[IO.File]::WriteAllText($meta, ($previous | ConvertTo-Json -Depth 5))
New-TestPackage 'two'
& $script -StageDirectory $zipTarget | Out-Null
if ([IO.File]::Exists((Join-Path $zipTarget 'legacy.dll')) -or
    [IO.File]::Exists((Join-Path $zipTarget 'Uninstall-Parity.ps1')) -or
    (Get-Content -LiteralPath (Join-Path $zipTarget 'parity-installed.json') -Raw | ConvertFrom-Json).files.path -notcontains 'web\new.js') {
    throw 'A standalone ZIP upgrade failed to maintain its inventory.'
}
$lock = [IO.File]::Open($retired, 'Open', 'Read', 'Read')
try {
    $blocked = $false
    try { Invoke-TestUpdate } catch { $blocked = $true }
    if (!$blocked) { throw 'Expected a locked obsolete DLL to stop the update.' }
} finally { $lock.Dispose() }
Assert-Version 'one'
$lock = [IO.File]::Open($meta, 'Open', 'Read', 'Read')
try {
    $blocked = $false
    try { & $script -StageDirectory $target | Out-Null } catch { $blocked = $true }
    if (!$blocked) { throw 'Expected a locked inventory to stop the update.' }
} finally { $lock.Dispose() }
Assert-Version 'one'
# The ZIP can update an existing Setup installation without -RegisterUninstall.
& $script -StageDirectory $target | Out-Null
Assert-Version 'two'
$updated = Get-Content -LiteralPath $meta -Raw | ConvertFrom-Json
if ($updated.bluetooth -ne 'parity' -or $updated.files.path -notcontains 'web\new.js' -or $updated.files.path -contains 'legacy.dll') {
    throw 'ZIP over Setup left the uninstaller with an incorrect inventory.'
}
[IO.File]::WriteAllText($asset, 'damaged')
Invoke-TestUpdate
Assert-Version 'two'
# Repair must tolerate a broken inventory without guessing which files to remove.
[IO.File]::WriteAllText($meta, '{broken')
Invoke-TestUpdate 3>$null
Assert-Version 'two'
[IO.File]::WriteAllText((Join-Path $app 'web/test.js'), 'corrupt archive')
$blocked = $false
try { Invoke-TestUpdate } catch { $blocked = $_.Exception.Message -like '*verification failed*' }
if (!$blocked) { throw 'Expected a corrupt package to fail validation.' }
Assert-Version 'two'
if ([IO.File]::ReadAllText($sentinel) -ne 'keep') { throw 'Unmanaged data changed.' }
if ([IO.File]::ReadAllText($custom) -ne 'user edits') { throw 'User edits to a retired asset changed.' }
if ([IO.File]::ReadAllText($outside) -ne 'outside') { throw 'The old inventory affected a file outside the install root.' }
Write-Output 'Desktop update passed Setup, ZIP, ZIP over Setup, no-op, obsolete file cleanup, locked DLL and inventory rollback, retry, asset and inventory repair, corrupt package and user file preservation.'
