# Shared by the package builders and the independent staging test. No machine setup.
function Assert-ParityChecksum {
    param([Parameter(Mandatory)][string]$File)
    $line = [IO.File]::ReadAllText("$File.sha256").TrimEnd([char[]]"`r`n")
    if ($line -ne "$((Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash)  $([IO.Path]::GetFileName($File))") {
        throw 'The installer checksum or filename does not match the sidecar.'
    }
}

function Assert-ParityRuntime {
    param([Parameter(Mandatory)][string]$Directory, [string[]]$Names)
    $manifest = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../native/parity-runtime.json') | ConvertFrom-Json
    $entries = @($manifest.files.PSObject.Properties)
    if ($entries.Count -ne 19) { throw 'Review the native payload manifest before packaging.' }
    if ($Names -and (Compare-Object @($Names | ForEach-Object { $_.Replace('\','/') }) @($entries.Name))) {
        throw 'Packaged runtime list differs from the reviewed native payload.'
    }
    foreach ($entry in $entries) {
        if ($entry.Name -notmatch '^(models/)?[a-z0-9_.-]+\.(dll|onnx|tar\.gz)$' -or $entry.Value -notmatch '^[0-9a-f]{64}$') {
            throw 'Invalid native payload manifest entry.'
        }
        $file = Join-Path $Directory $entry.Name
        if (!(Test-Path -LiteralPath $file -PathType Leaf) -or
            (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $entry.Value) {
            throw "Unrecognized release input $($entry.Name). Check native/parity-runtime.json and native/PROVENANCE.txt."
        }
    }
    Write-Host "Verified $($entries.Count) reviewed native audio files."
}

function Assert-ParitySignature {
    param([Parameter(Mandatory)][string]$File, [Parameter(Mandatory)][string]$Thumbprint)
    $signature = Get-AuthenticodeSignature -LiteralPath $File
    if ($signature.Status -ne 'Valid' -or !$signature.TimeStamperCertificate -or
        $signature.SignerCertificate.Thumbprint -ne $Thumbprint) {
        throw "Publisher or timestamp check failed for $([IO.Path]::GetFileName($File))."
    }
}

function Invoke-ParitySigning {
    param([Parameter(Mandatory)][string]$File, [Parameter(Mandatory)][string]$Thumbprint)
    if ($Thumbprint -notmatch '^[0-9A-Fa-f]{40}$') { throw 'Use the signing certificate thumbprint from CurrentUser\My.' }
    $cert = Get-Item -LiteralPath "Cert:\CurrentUser\My\$Thumbprint" -ErrorAction Stop
    $purposes = @($cert.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.37' } |
        ForEach-Object { $_.EnhancedKeyUsages } | ForEach-Object { $_.Value })
    if (!$cert.HasPrivateKey -or $cert.NotAfter -lt [DateTime]::Now -or $cert.NotBefore -gt [DateTime]::Now -or
        '1.3.6.1.5.5.7.3.3' -notin $purposes) {
        throw 'The selected certificate must be current and usable for code signing.'
    }
    $kits = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Windows Kits\10\bin'
    $tool = Get-ChildItem -LiteralPath $kits -Directory | Where-Object { $_.Name -match '^\d+(\.\d+){3}$' } |
        Sort-Object { [Version]$_.Name } -Descending | ForEach-Object { Join-Path $_.FullName 'x64\signtool.exe' } |
        Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
    if (!$tool) { throw 'Install the Microsoft Windows SDK with SignTool.' }
    & $tool sign /sha1 $Thumbprint /s My /fd SHA256 /tr 'https://timestamp.digicert.com' /td SHA256 $File
    if ($LASTEXITCODE) { throw 'SignTool did not complete a timestamped signature.' }
    Assert-ParitySignature -File $File -Thumbprint $Thumbprint
}
