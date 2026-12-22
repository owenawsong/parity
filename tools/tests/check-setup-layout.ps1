param([Parameter(Mandatory)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$dir = [IO.Directory]::CreateDirectory([IO.Path]::GetFullPath($OutputDirectory))
$exe = Join-Path $dir.FullName 'SetupLayout.exe'
$csc = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
& $csc /nologo /target:exe /main:SetupLayout /platform:x64 /optimize+ "/out:$exe" `
    "/win32manifest:$(Join-Path $root 'installer/ParitySetup.manifest')" `
    "/win32icon:$(Join-Path $root 'src/Pairside/Pairside.ico')" /r:System.IO.Compression.dll `
    /r:System.IO.Compression.FileSystem.dll /r:System.ServiceProcess.dll `
    (Join-Path $root 'installer/ParitySetup.cs') (Join-Path $root 'installer/SetupAppearance.cs') `
    (Join-Path $root 'installer/AdapterCheck.cs') (Join-Path $root 'installer/BluetoothProvisioning.cs') `
    (Join-Path $PSScriptRoot 'SetupLayout.cs')
if ($LASTEXITCODE) { throw 'Layout verification compile failed.' }
& $exe $dir.FullName
if ($LASTEXITCODE) { throw 'Layout verification failed.' }
