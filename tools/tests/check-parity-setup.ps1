param([Parameter(Mandatory)][string]$Setup, [switch]$CheckUi, [string]$ArtworkPack, [switch]$RequireDeviceArtwork,
    [string]$SigningThumbprint, [switch]$VerifyRuntime, [string]$PreviousDesktop, [string]$CandidateZip)

$ErrorActionPreference = 'Stop'
$exe = (Get-Item -LiteralPath $Setup).FullName
. (Join-Path $PSScriptRoot '../ParityPackaging.ps1')
if ($SigningThumbprint) { Assert-ParitySignature -File $exe -Thumbprint $SigningThumbprint }
if ($VerifyRuntime -or $SigningThumbprint -or (Test-Path -LiteralPath "$exe.sha256")) {
    Assert-ParityChecksum -File $exe
}
if (!!$PreviousDesktop -ne !!$CandidateZip) { throw 'To test an upgrade provide both PreviousDesktop and CandidateZip.' }
$stage = Join-Path ([IO.Path]::GetTempPath()) ('parity-package-' + [Guid]::NewGuid().ToString('N'))
$desktop = Join-Path $stage 'desktop'
$bluetooth = Join-Path $stage 'bluetooth'
$serviceKeys = 'WPodsService', 'ParityBluetoothService', 'usbip2_ude'
function Get-ServicePaths {
    foreach ($name in $serviceKeys) {
        $service = Get-ItemProperty -LiteralPath "HKLM:\SYSTEM\CurrentControlSet\Services\$name" -ErrorAction SilentlyContinue
        "$name=$($service.ImagePath)"
    }
}
function Expand-Setup([string]$Mode, [string]$Target) {
    $process = Start-Process -FilePath $exe -ArgumentList "$Mode `"$Target`"" -WindowStyle Hidden -Wait -PassThru
    if ($process.ExitCode) { throw "Setup $Mode failed ($($process.ExitCode))." }
}
$before = @(Get-ServicePaths)
[IO.Directory]::CreateDirectory($stage) | Out-Null
Expand-Setup '--verify-package' $desktop
Expand-Setup '--verify-bluetooth-package' $bluetooth
if ($VerifyRuntime -or $SigningThumbprint) { Assert-ParityRuntime -Directory $desktop }
$version = [Diagnostics.FileVersionInfo]::GetVersionInfo($exe).FileVersion
foreach ($path in $exe, (Join-Path $desktop 'Pairside.exe'), (Join-Path $desktop 'Pairside.dll'),
        (Join-Path $bluetooth 'Parity.Bluetooth.exe'), (Join-Path $bluetooth 'Parity.Bluetooth.dll')) {
    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($path)
    $fileVersion = $info.FileVersion
    if ($info.CompanyName -cne 'Parity' -or $info.ProductName -cne 'Parity' -or
        $info.ProductVersion -cnotin @($version, "$version.0")) {
        throw "Incorrect Parity product identity or revision in $path."
    }
    if (!$fileVersion -or $fileVersion.TrimEnd() -notin @($version, "$version.0")) {
        throw "Version mismatch between Setup $version and $($path) $fileVersion."
    }
    if ($SigningThumbprint) { Assert-ParitySignature -File $path -Thumbprint $SigningThumbprint }
}
Write-Output "Setup, desktop and Bluetooth version $version."
$manifest = Get-Content -LiteralPath (Join-Path $desktop 'parity-installed.json') -Raw | ConvertFrom-Json
if ($manifest.bluetooth -ne 'parity') { throw 'The packaged desktop does not target Parity Bluetooth.' }
if (!(Test-Path -LiteralPath (Join-Path $desktop 'Pairside.dll') -PathType Leaf)) { throw 'Missing desktop assembly.' }
foreach ($entry in $manifest.files) {
    if ((Get-FileHash -LiteralPath (Join-Path $desktop $entry.path)).Hash -ne $entry.sha256) {
        throw "Staged hash mismatch for $($entry.path)."
    }
}
foreach ($name in 'Parity.Bluetooth.exe', 'Parity.Bluetooth.dll', 'Remove-ParityBluetooth.ps1', 'UsbIpShutdownTask.ps1', 'USBip-0.9.8.1-x64.exe') {
    if (!(Test-Path -LiteralPath (Join-Path $bluetooth $name) -PathType Leaf)) { throw "Missing $name in the Bluetooth payload." }
}
if (Get-ChildItem -LiteralPath $stage -Recurse -Filter 'WPods*.exe' | Select-Object -First 1) {
    throw 'A WPods executable was found in the standalone package.'
}
$driver = Join-Path $bluetooth 'USBip-0.9.8.1-x64.exe'
$signature = Get-AuthenticodeSignature -LiteralPath $driver
if ($signature.Status -ne 'Valid' -or ($signature.SignerCertificate.SubjectName.Format($true) -split '\r?\n') -cnotcontains 'O=Cloudyne Systems (Scheibling Consulting AB)' -or
    (Get-FileHash -LiteralPath $driver).Hash -ne '38cad6d4432b52d5bb9409d9ad03b72fdffc4ada4cd3a48fbeCA1A2752A8518A') {
    throw 'The bundled USB/IP installer failed package verification.'
}
# Validate the complete catalog on every run. Only browser interaction needs Playwright.
if ($CheckUi) {
    # Run in isolation so the settings assembly is unlocked before staged uninstall.
    $shell = (Get-Command pwsh.exe -ErrorAction Stop).Source
    & $shell -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'check-quick-controls.ps1') -Desktop $desktop
    if ($LASTEXITCODE) { throw 'Quick controls failed in the extracted desktop.' }
}
$mode = if ($ArtworkPack) { (Resolve-Path -LiteralPath $ArtworkPack).Path }
        elseif ($CheckUi -or $RequireDeviceArtwork) { '--bundled' }
        else { '--media-only' }
& python (Join-Path $PSScriptRoot 'check-packaged-ui.py') $desktop $mode
if ($LASTEXITCODE) { throw 'The packaged UI check failed.' }
if ($mode -ne '--media-only') {
    & python (Join-Path $PSScriptRoot 'check-first-run.py') (Join-Path $desktop 'web')
    if ($LASTEXITCODE) { throw 'The packaged first-run check failed.' }
}
if ($CheckUi) {
    # Run against the extracted app. The source build can have a different catalog or UI flavor.
    foreach ($check in 'shell-ui', 'overview-ui', 'sound-ui', 'spatial-stage', 'input-mixer',
                       'controls-ui', 'pulse-ui', 'battery-history') {
        & python (Join-Path $PSScriptRoot "check-$check.py") (Join-Path $desktop 'web')
        if ($LASTEXITCODE) { throw "The packaged $check check failed." }
    }
}
if ($PreviousDesktop) {
    & (Join-Path $PSScriptRoot 'check-package-upgrade.ps1') -PreviousDesktop $PreviousDesktop -CandidateDesktop $desktop -CandidateZip $CandidateZip
}
$sentinel = Join-Path $desktop 'unmanaged.txt'
Set-Content -LiteralPath $sentinel -Value 'Unmanaged file'
$ps = Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell/v1.0/powershell.exe'
& $ps -NoProfile -NonInteractive -ExecutionPolicy Bypass -File (Join-Path $desktop 'Uninstall-Parity.ps1') -StageDirectory $desktop
$left = @(Get-ChildItem -LiteralPath $desktop -Force)
if ($LASTEXITCODE -or $left.Count -ne 1 -or $left[0].FullName -ne $sentinel) { throw 'Staged desktop removal failed.' }
if (Compare-Object $before @(Get-ServicePaths)) { throw 'Setup verification changed a Windows service path.' }
Write-Output "Verified $($manifest.files.Count) desktop files, the standalone Bluetooth payload, and staged removal."
Write-Output "Staged files: $stage"
