# Exercise only the pure dialog decision and a disposable, staged desktop.
$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot '../uninstall-parity-desktop.ps1'
$parseErrors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile($source, [ref]$null, [ref]$parseErrors)
if ($parseErrors.Count) { throw $parseErrors[0] }
$choice = $ast.Find({
    param($node)
    $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Get-ParityRemovalPlan'
}, $true)
if (!$choice) { throw 'Missing removal choice function.' }
# Load just the function. Running the whole file without a stage would start a live uninstall.
. ([scriptblock]::Create($choice.Extent.Text))
Add-Type -AssemblyName System.Windows.Forms
foreach ($answer in [Enum]::GetValues([Windows.Forms.DialogResult])) {
    $expected = switch ($answer.ToString()) {
        'Yes' { 'Both' }
        'No' { 'DesktopOnly' }
        default { 'Cancel' }
    }
    if ((Get-ParityRemovalPlan $answer) -ne $expected) { throw "Incorrect action for $answer." }
}
if ((Get-ParityRemovalPlan $null) -ne 'Cancel') { throw 'An unanswered prompt must cancel.' }

$root = Join-Path ([IO.Path]::GetTempPath()) ('parity-removal-' + [guid]::NewGuid().ToString('N'))
$stage = Join-Path $root 'desktop'
$remover = Join-Path $stage 'Uninstall-Parity.ps1'
$inventory = Join-Path $stage 'parity-installed.json'
$lockFile = Join-Path $root '.desktop.install.lock'
$app = Join-Path $stage 'Pairside.exe'
[void][IO.Directory]::CreateDirectory($stage)
Copy-Item -LiteralPath $source -Destination $remover
[IO.File]::WriteAllText($app, 'fixture')
[IO.File]::WriteAllText($inventory, '{}')
$failed = $false
try { & $remover -StageDirectory $stage } catch {
    if ($_.Exception.Message -notlike '*verified Parity installation*') { throw }
    $failed = $true
}
if (!$failed -or [IO.File]::Exists($lockFile) -or ![IO.File]::Exists($app)) {
    throw 'Invalid inventory should release the lock and preserve the desktop.'
}
[IO.File]::WriteAllText($inventory, '{"product":"Parity","schema":1,"bluetooth":"parity","files":[{"path":"Pairside.exe"}]}')
& $remover -StageDirectory $stage
if ([IO.Directory]::Exists($stage) -or [IO.File]::Exists($lockFile)) { throw 'Staged uninstall left files or a lock.' }
[IO.Directory]::Delete($root)
Write-Output 'Passed removal choices, lock release on error and staged desktop removal.'
