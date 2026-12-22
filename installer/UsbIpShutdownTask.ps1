param([ValidateSet('CheckAbsent', 'Record', 'Acquire', 'Release')][string]$Operation)

# Called under the Parity setup mutex. Only the installer calls Record, after checking the name was free
# and installing its pinned USB/IP package. Existing driver installations never acquire a receipt.
function Get-UsbIpShutdownTask {
    $scheduler = New-Object -ComObject Schedule.Service
    $scheduler.Connect()
    $root = $scheduler.GetFolder('\')
    try { return $root.GetTask('USBip Detach All On Reboot Or Shutdown') }
    catch {
        if ($_.Exception.GetBaseException().HResult -eq -2147024894) { return $null } # ERROR_FILE_NOT_FOUND
        throw
    }
}

function Get-UsbIpTaskFingerprint($Task) {
    if (!$Task) { return }
    [xml]$xml = $Task.Xml
    $ns = [Xml.XmlNamespaceManager]::new($xml.NameTable)
    $ns.AddNamespace('t', 'http://schemas.microsoft.com/windows/2004/02/mit/task')
    $actions = $xml.SelectNodes('/t:Task/t:Actions/*', $ns)
    $expected = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'USBip\usbip.exe'
    if ($actions.Count -ne 1 -or $actions[0].LocalName -ne 'Exec' -or
        $actions[0].SelectSingleNode('t:Command', $ns).InnerText -ne $expected -or
        $actions[0].SelectSingleNode('t:Arguments', $ns).InnerText -cne 'detach --all=closeonly' -or
        $xml.SelectSingleNode('/t:Task/t:RegistrationInfo/t:Author', $ns).InnerText -cne 'USBip Installer') { return }
    $enabled = $xml.SelectSingleNode('/t:Task/t:Settings/t:Enabled', $ns)
    if ($enabled) { [void]$enabled.ParentNode.RemoveChild($enabled) }
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($xml.OuterXml))).Replace('-', '') }
    finally { $sha.Dispose() }
}

function Get-UsbIpTaskReceipt {
    $key = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SOFTWARE\Parity\Installer')
    if ($key) { try { return $key.GetValue('UsbIpShutdownTask') } finally { $key.Dispose() } }
}

function Set-UsbIpTaskReceipt([string]$Receipt) {
    $key = [Microsoft.Win32.Registry]::LocalMachine.CreateSubKey('SOFTWARE\Parity\Installer')
    try {
        if ($Receipt) { $key.SetValue('UsbIpShutdownTask', $Receipt) }
        else { $key.DeleteValue('UsbIpShutdownTask', $false) }
    } finally { $key.Dispose() }
}

function Test-UsbIpTaskRemoval {
    # The USB/IP uninstaller deletes this task by name, even if someone replaced its definition.
    $task = Get-UsbIpShutdownTask
    if (!$task) { return $true }
    $fingerprint = Get-UsbIpTaskFingerprint $task
    $receipt = Get-UsbIpTaskReceipt
    return $fingerprint -and $receipt -cmatch "^(idle|restore|preserve):$fingerprint$"
}

function Invoke-UsbIpTaskOperation([string]$Action) {
    $task = Get-UsbIpShutdownTask
    if ($Action -eq 'CheckAbsent') {
        if ($task) { throw 'USB/IP setup would overwrite an existing shutdown task.' }
        return
    }
    $hash = Get-UsbIpTaskFingerprint $task
    if ($Action -eq 'Record') {
        # Even a partially installed driver can be retained for later removal.
        Set-UsbIpTaskReceipt $(if ($hash) { "idle:$hash" })
        return
    }
    $receipt = Get-UsbIpTaskReceipt
    if (!$hash -or !$receipt) { return }
    if ($Action -eq 'Acquire' -and $receipt -ceq "idle:$hash") {
        if ($task.Enabled) {
            # Persist the initial state before changing it so rollback and interrupted installations can recover.
            Set-UsbIpTaskReceipt "restore:$hash"
            $task.Enabled = $false
        } else {
            Set-UsbIpTaskReceipt "preserve:$hash"
        }
    } elseif ($Action -eq 'Release' -and $receipt -ceq "restore:$hash") {
        if (!$task.Enabled) { $task.Enabled = $true }
        Set-UsbIpTaskReceipt "idle:$hash"
    } elseif ($Action -eq 'Release' -and $receipt -ceq "preserve:$hash") {
        Set-UsbIpTaskReceipt "idle:$hash"
    }
}

if ($Operation) {
    $ErrorActionPreference = 'Stop'
    Invoke-UsbIpTaskOperation $Operation
}
