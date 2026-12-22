# Run in its own PowerShell 7.6+ process against a compiled desktop directory.
# Load the same generated JSON reader used by the installed app. Do not open the user's settings.
param([Parameter(Mandatory)][string]$Desktop)

$ErrorActionPreference = 'Stop'
$assembly = [Reflection.Assembly]::LoadFrom((Get-Item -LiteralPath (Join-Path $Desktop 'Pairside.dll')).FullName)
$constructor = $assembly.GetType('WPods.Core.SettingsStore').GetConstructor(
    [Reflection.BindingFlags]'NonPublic,Instance', $null, [type[]]@([string], [string]), $null)
if (!$constructor) { throw 'Test settings constructor unavailable.' }
$directory = [IO.Directory]::CreateTempSubdirectory('parity-quick-controls-').FullName
function Open-TrayTestSettings {
    $constructor.Invoke(@($directory, "$directory/legacy.json"))
}

$file = Join-Path $directory 'settings.json'
try {
    foreach ($fixture in @('{"ui":{"reduceMotion":true}}', '{"ui":{"reduceMotion":true,"quickControls":11}}',
        '{"ui":{"reduceMotion":true,"quickControls":59}}','{"ui":{"reduceMotion":true,"quickControls":64}}')) {
        Set-Content -LiteralPath $file -Value $fixture
        $settings = Open-TrayTestSettings
        if ($settings.Ui.QuickControls -ne 57 -or !$settings.Ui.ReduceMotion -or !$settings.Ui.LargeTrayArtwork) {
            throw 'Missing, untouched or invalid shortcut preferences did not receive the current defaults.'
        }
    }
    Set-Content -LiteralPath $file -Value '{"ui":{"reduceMotion":true,"largeTrayArtwork":false}}'
    $settings = Open-TrayTestSettings
    if ($settings.Ui.LargeTrayArtwork -ne $false) { throw 'An explicit Compact choice was overwritten.' }
    foreach ($value in 0..63) {
        $prefs = $settings.Ui.'<Clone>$'()
        $prefs.QuickControls = $value
        $prefs.QuickAudioConfigured = $true
        $prefs.LargeTrayArtwork = ($value % 2 -eq 1)
        $prefs.HideOverviewPlayer = ($value % 4 -ge 2)
        $settings.SetUi($prefs)
        $settings = Open-TrayTestSettings
        if ($settings.Ui.LargeTrayArtwork -ne ($value % 2 -eq 1) -or $settings.Ui.HideOverviewPlayer -ne ($value % 4 -ge 2)) {
            throw 'Overview and tray choices did not independently survive an app restart.'
        }
        if ($settings.Ui.QuickControls -ne $value -or !$settings.Ui.QuickAudioConfigured -or !$settings.Ui.ReduceMotion) {
            throw "Quick control preferences failed to round-trip for $value."
        }
    }
    $deviceSetter = $settings.GetType().GetMethod('Set', [Reflection.BindingFlags]'NonPublic,Instance')
    $one = [uint64]0x010203040506
    $two = [uint64]0x010203040507
    $first = $settings.Get($one).'<Clone>$'()
    $first.ReversePracticePitch = $true
    $deviceSetter.Invoke($settings,@($one,$first))
    $settings = Open-TrayTestSettings
    if (!$settings.Get($one).ReversePracticePitch -or $settings.Get($two).ReversePracticePitch) {
        throw 'Practice direction did not persist independently for each pair.'
    }
    Write-Output 'Practice direction survived reload without affecting another device.'
    Write-Output 'Quick control defaults, upgrade, empty selection, single shortcuts and persistence passed.'
}
finally {
    [IO.File]::Delete($file)
    [IO.Directory]::Delete($directory, $false)
}
