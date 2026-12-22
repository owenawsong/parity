param([string]$StageDirectory)

$ErrorActionPreference = 'Stop'
$live = !$StageDirectory
$directory = if ($live) {
    Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Programs/Pairside'
} else {
    [IO.Path]::GetFullPath($StageDirectory)
}
$directory = (Get-Item -LiteralPath $directory -Force).FullName
$program = Join-Path $directory 'Pairside.exe'
$manifestPath = Join-Path $directory 'parity-installed.json'
$scriptPath = Join-Path $directory 'Uninstall-Parity.ps1'

function Assert-PhysicalPath([string]$Path) {
    if ((Get-Item -LiteralPath $Path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "A link blocks uninstallation at $Path."
    }
}

function Get-ManagedPath([string]$Relative) {
    if ([string]::IsNullOrWhiteSpace($Relative) -or $Relative -match '[:*?]' -or [IO.Path]::IsPathRooted($Relative)) {
        throw 'Invalid Parity installation manifest.'
    }
    $parts = $Relative -split '[/\\]'
    if ($parts -contains '..' -or $parts -contains '.' -or $parts -contains '') {
        throw 'Invalid Parity installation path.'
    }
    $path = $directory
    foreach ($part in $parts) {
        $path = Join-Path $path $part
        if (Test-Path -LiteralPath $path) { Assert-PhysicalPath $path }
    }
    return $path
}

function Get-ParityRemovalPlan([string]$Answer) {
    if ($Answer -ceq 'Yes') { return 'Both' }
    if ($Answer -ceq 'No') { return 'DesktopOnly' }
    return 'Cancel'
}

try {
    Assert-PhysicalPath $directory
    $keptBluetooth = $false
    if ($live) {
        Add-Type -AssemblyName System.Windows.Forms
        if ([Windows.Forms.MessageBox]::Show(
            'Remove the Parity desktop app from your Windows account? Your preferences will be kept. If Parity Bluetooth controls are installed, you can choose what to do with them next.',
            'Uninstall Parity', 'YesNo', 'Question', 'Button2') -ne 'Yes') { return }
    }

    $lockPath = Join-Path (Split-Path -Parent $directory) ('.' + (Split-Path -Leaf $directory) + '.install.lock')
    # Select the FileOptions overload explicitly. A string can bind to the Boolean overload.
    $updateLock = [IO.FileStream]::new($lockPath, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite,
        [IO.FileShare]::None, 1, [IO.FileOptions]::DeleteOnClose)
    try {
        # Setup may have updated the inventory while the first prompt was open.
        Assert-PhysicalPath $manifestPath
        Assert-PhysicalPath $scriptPath
        $manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($manifest.product -ne 'Parity' -or $manifest.schema -ne 1 -or $manifest.files.path -notcontains 'Pairside.exe') {
            throw 'This folder does not contain a verified Parity installation.'
        }
        if (Get-Process -Name Pairside -ErrorAction SilentlyContinue | Where-Object Path -eq $program) {
            throw 'Quit Parity from its tray menu before uninstalling.'
        }
        $paths = @(foreach ($entry in $manifest.files) { Get-ManagedPath $entry.path })
        if ($live -and $manifest.bluetooth -eq 'parity') {
            $plan = 'DesktopOnly'
            $folder = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'Parity Bluetooth'
            $remover = Join-Path $folder 'Remove-ParityBluetooth.ps1'
            $component = (Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Parity\Installer' -ErrorAction SilentlyContinue).OwnsBluetoothFolder
            if ($component -eq 1 -or (Test-Path -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Services\ParityBluetoothService')) {
                $answer = [Windows.Forms.MessageBox]::Show(
                    ("Also remove Parity Bluetooth controls for everyone on this PC?`r`n`r`n" +
                     "Yes - Remove the desktop app and ask for administrator approval to restore Windows Bluetooth. Devices may disconnect. Other users will lose Parity controls.`r`n`r`n" +
                     "No - Remove only your desktop app. Keep the shared Bluetooth service and driver installed.`r`n`r`n" +
                     'Cancel - Keep everything installed.'),
                    'Shared Bluetooth controls', 'YesNoCancel', 'Question', 'Button3')
                $plan = Get-ParityRemovalPlan $answer
                if ($plan -eq 'Cancel') { return }
                $keptBluetooth = $plan -eq 'DesktopOnly'
            }
            if ($plan -eq 'Both') {
                Assert-PhysicalPath $folder
                Assert-PhysicalPath $remover
                $powershell = Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell/v1.0/powershell.exe'
                $result = Start-Process -FilePath $powershell -Verb RunAs -ArgumentList (
                    '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{0}"' -f $remover
                ) -WindowStyle Hidden -Wait -PassThru
                if ($result.ExitCode -notin 0, 3010) {
                    throw 'Parity kept the desktop app installed so you can retry Bluetooth removal.'
                }
                if ($result.ExitCode -eq 3010) {
                    [void][Windows.Forms.MessageBox]::Show('Restart Windows when convenient to finish removing the USB/IP driver.', 'Parity', 'OK', 'Information')
                }
            }
        }
        $folders = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($path in $paths) {
            if (Test-Path -LiteralPath $path -PathType Leaf) { Remove-Item -LiteralPath $path -Force }
            $parent = Split-Path -Parent $path
            while ($parent -and $parent -ne $directory) {
                [void]$folders.Add($parent)
                $parent = Split-Path -Parent $parent
            }
        }
        foreach ($folder in ($folders | Sort-Object Length -Descending)) {
            if ((Test-Path -LiteralPath $folder -PathType Container) -and
                !(Get-ChildItem -LiteralPath $folder -Force | Select-Object -First 1)) {
                Remove-Item -LiteralPath $folder
            }
        }
        if ($live) {
            $shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'Parity.lnk'
            if (Test-Path -LiteralPath $shortcut -PathType Leaf) {
                $shell = New-Object -ComObject WScript.Shell
                if ($shell.CreateShortcut($shortcut).TargetPath -eq $program) { Remove-Item -LiteralPath $shortcut }
            }
            $startup = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
            $command = (Get-ItemProperty -LiteralPath $startup -Name Pairside -ErrorAction SilentlyContinue).Pairside
            if ($command -and $command.StartsWith('"' + $program + '" ', [StringComparison]::OrdinalIgnoreCase)) {
                Remove-ItemProperty -LiteralPath $startup -Name Pairside
            }
            $entry = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\ParityDesktop'
            if (Test-Path -LiteralPath $entry) { Remove-Item -LiteralPath $entry }
        }
        Remove-Item -LiteralPath $manifestPath, $scriptPath
        if (!(Get-ChildItem -LiteralPath $directory -Force | Select-Object -First 1)) { Remove-Item -LiteralPath $directory }
    } finally {
        $updateLock.Dispose()
    }
    if ($live) {
        $message = 'The Parity desktop app was removed from your account.'
        if ($keptBluetooth) {
            $message += "`r`n`r`nParity Bluetooth controls were left installed for this PC. To remove them later, run Parity Setup, select Desktop app only, then uninstall Parity from Installed apps and choose Yes for shared Bluetooth controls."
        }
        [void][Windows.Forms.MessageBox]::Show($message, 'Uninstall Parity', 'OK', 'Information')
    }
} catch {
    if ($live) {
        Add-Type -AssemblyName System.Windows.Forms
        [void][Windows.Forms.MessageBox]::Show($_.Exception.Message, 'Uninstall Parity', 'OK', 'Warning')
    }
    throw
}
