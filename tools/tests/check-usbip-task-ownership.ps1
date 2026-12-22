$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '../..')
. (Join-Path $root 'installer/UsbIpShutdownTask.ps1')

# Test the production policy with an in-memory task and receipt. No task scheduler or registry writes.
$script:task = $null
$script:receipt = $null
function Get-UsbIpShutdownTask { return $script:task }
function Get-UsbIpTaskReceipt { return $script:receipt }
function Set-UsbIpTaskReceipt([string]$Receipt) { $script:receipt = $Receipt }
function Check([bool]$Ok, [string]$Message) { if (!$Ok) { throw $Message } }
$exe = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'USBip\usbip.exe'
$definition = @"
<Task xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo><Author>USBip Installer</Author></RegistrationInfo>
  <Settings><Enabled>true</Enabled></Settings><Actions><Exec><Command>$exe</Command>
  <Arguments>detach --all=closeonly</Arguments></Exec></Actions>
</Task>
"@
function New-TestTask { [pscustomobject]@{ Xml = $definition; Enabled = $true } }

Invoke-UsbIpTaskOperation CheckAbsent
Invoke-UsbIpTaskOperation Record
Check (!$receipt -and (Test-UsbIpTaskRemoval)) 'Absent task produced a claim.'
$script:task = New-TestTask
$blocked = $false
try { Invoke-UsbIpTaskOperation CheckAbsent } catch { $blocked = $true }
Check $blocked 'Existing task would have been overwritten by USB/IP Setup.'
Invoke-UsbIpTaskOperation Acquire
Invoke-UsbIpTaskOperation Release
Check ($task.Enabled -and !$receipt -and !(Test-UsbIpTaskRemoval)) 'A pre-existing shared task was claimed.'

Invoke-UsbIpTaskOperation Record
Invoke-UsbIpTaskOperation Acquire
Check (!$task.Enabled -and $receipt.StartsWith('restore:') -and (Test-UsbIpTaskRemoval)) 'Fresh provision failed to acquire the task.'
$task.Xml = $definition.Replace('<Enabled>true</Enabled>', '<Enabled>false</Enabled>')
Invoke-UsbIpTaskOperation Acquire
Invoke-UsbIpTaskOperation Release
Check ($task.Enabled -and $receipt.StartsWith('idle:')) 'Rollback did not restore the enabled state.'
Invoke-UsbIpTaskOperation Acquire
Check (!$task.Enabled -and $receipt.StartsWith('restore:')) 'A retry after rollback failed.'
$task.Enabled = $true
Invoke-UsbIpTaskOperation Acquire
Check $task.Enabled 'An upgrade reversed an explicit user enable.'

$task.Enabled = $false
$task.Xml = $task.Xml.Replace('</Settings>', '<Hidden>true</Hidden></Settings>')
Invoke-UsbIpTaskOperation Release
Check (!$task.Enabled -and !(Test-UsbIpTaskRemoval)) 'A replacement or edited task could be enabled or deleted.'
$script:task = $null
Check (Test-UsbIpTaskRemoval) 'An already removed task blocked driver cleanup.'
Invoke-UsbIpTaskOperation Release
Check (!$task) 'Removal recreated a deleted task.'

$script:task = New-TestTask
$task.Enabled = $false
Invoke-UsbIpTaskOperation Record
Invoke-UsbIpTaskOperation Acquire
Check (!$task.Enabled -and $receipt.StartsWith('preserve:')) 'A disabled task lost its original state.'
Invoke-UsbIpTaskOperation Release
Check (!$task.Enabled) 'Removal enabled a previously disabled task.'
$task.Xml = $definition.Replace('detach --all=closeonly', 'list')
Invoke-UsbIpTaskOperation Record
Check (!$receipt -and !(Test-UsbIpTaskRemoval)) 'A foreign action received a vendor task receipt.'
Write-Output 'USB/IP task ownership, upgrade, rollback, removal, and external-change fixtures passed.'
