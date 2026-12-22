# Private test fixtures only. No real signing key, installer or network needed.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../ParityPackaging.ps1')
$root = [IO.Path]::GetTempPath()
$leaf = 'parity-input-test-' + [guid]::NewGuid().ToString('N')
$area = [IO.Directory]::CreateDirectory((Join-Path $root $leaf))
function Expect-InvalidReleaseInput([scriptblock]$Check, [string]$Reason) {
    try { & $Check }
    catch {
        if ($_.Exception.Message.Contains($Reason)) { return }
        throw
    }
    throw "Expected release validation to reject $Reason."
}
try {
    $file = Join-Path $area.FullName 'Parity-Test.exe'
    [IO.File]::WriteAllText($file, 'test payload')
    $line = (Get-FileHash -LiteralPath $file).Hash.ToLowerInvariant() + '  Parity-Test.exe'
    [IO.File]::WriteAllText("$file.sha256", $line)
    Assert-ParityChecksum $file
    [IO.File]::WriteAllText("$file.sha256", $line.Replace('Parity-Test.exe', 'Parity-Other.exe'))
    Expect-InvalidReleaseInput { Assert-ParityChecksum $file } 'checksum or filename'
    [IO.File]::WriteAllText("$file.sha256", $line)
    [IO.File]::AppendAllText($file, 'changed')
    Expect-InvalidReleaseInput { Assert-ParityChecksum $file } 'checksum or filename'
    Expect-InvalidReleaseInput { Invoke-ParitySigning -File $file -Thumbprint 'invalid' } 'thumbprint'
    Expect-InvalidReleaseInput { Assert-ParityRuntime $area.FullName @('other.dll') } 'runtime list'
    [IO.File]::WriteAllText((Join-Path $area.FullName 'wpods_native.dll'), 'unknown DLL')
    Expect-InvalidReleaseInput { Assert-ParityRuntime $area.FullName } 'Unrecognized release input'
    Write-Output 'Release checks rejected a renamed or modified download, invalid signer, and substituted native dependency.'
} finally {
    if ($area.Name -eq $leaf -and $area.Parent.FullName.TrimEnd('\') -eq $root.TrimEnd('\')) {
        Remove-Item -LiteralPath $area.FullName -Recurse -Force
    }
}
